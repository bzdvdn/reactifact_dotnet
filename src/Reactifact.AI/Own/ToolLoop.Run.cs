using Microsoft.Extensions.Logging;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;

namespace Reactifact.AI;

public static partial class ToolLoop
{
    private static async Task<ToolLoopResult> DriveAsync(
        ILLMProvider provider,
        IReadOnlyList<LLMTool> tools,
        ToolLoopState state,
        ToolApprovalOutcome? pendingDecision,
        ToolLoopOptions options,
        IToolApprovalGate? gate,
        RuntimeResources resources,
        CancellationToken cancellationToken,
        Action<string, ProgressKind, IReadOnlyDictionary<string, object?>?>? progress,
        Action<ToolLoopEvent>? onEvent)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(tools);
        if (options.MaxIterations < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "MaxIterations must be positive");
        }
        if (options.MaxToolCalls < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "MaxToolCalls must be non-negative");
        }
        if (options.KeepRecentObservations is < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "KeepRecentObservations must be non-negative");
        }
        if (options.MaxObservationChars is < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "MaxObservationChars must be positive");
        }
        if (options.ToolRetryAttempts < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "ToolRetryAttempts must be positive");
        }
        if (options.ToolRetryDelay < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "ToolRetryDelay must be non-negative");
        }
        void Emit(ToolLoopEvent item)
        {
            options.OnEvent?.Invoke(item);
            onEvent?.Invoke(item);
        }

        var logger = ReactifactLog.CreateLogger(resources, "Reactifact.AI.ToolLoop");
        logger.LogDebug(
            "tool loop started tools={ToolCount} max_iterations={MaxIterations} max_tool_calls={MaxToolCalls} clarify={AllowClarify}",
            tools.Count, options.MaxIterations, options.MaxToolCalls, options.AllowClarify);
        var catalog = options.Catalog?.Fork(tools);
        var toolsForRun = catalog?.VisibleTools() ?? tools;
        var messages = new List<LLMMessage>(state.Messages);
        var observations = new List<ToolObservation>(state.Observations);
        var iterations = state.Iterations;
        var executed = state.ToolCallsExecuted;
        var asks = state.Asks;
        var lastAssistantText = "";
        var calledTools = new HashSet<string>(StringComparer.Ordinal);
        var stopReason = "completed";
        ToolLoopBudgetSource? budgetSource = null;
        var usage = new ToolUsage(state.PromptTokens, state.CompletionTokens, state.Cost);
        var loopClock = Stopwatch.StartNew();
        var query = messages.LastOrDefault(message => message.Role == LLMRole.User)?.Content ?? "";

        if (pendingDecision is not null && state.PendingCall is { } pending)
        {
            progress?.Invoke(
                FormatProgress(options.ResumingToolMessage, pending.Name, pending.ArgumentsJson)
                    ?? $"Resuming tool '{pending.Name}'…",
                ProgressKind.Tool,
                new Dictionary<string, object?> { ["tool"] = pending.Name, ["resuming"] = true });
            var calls = new List<LLMToolCall> { pending };
            calls.AddRange(state.PendingRemaining);
            var resumed = await ProcessCallsAsync(
                iterations + 1,
                calls,
                pendingDecision,
                toolsForRun,
                messages,
                observations,
                executed,
                options,
                gate,
                resources,
                cancellationToken,
                progress,
                Emit,
                calledTools).ConfigureAwait(false);
            executed = resumed.Executed;
            if (resumed.BudgetExhausted)
            {
                stopReason = "budget";
                budgetSource = ToolLoopBudgetSource.ToolCalls;
            }
            else if (resumed.Waiting is { } waiting)
            {
                return Waiting(messages, observations, waiting.Call, waiting.Remaining, iterations, executed, lastAssistantText, asks, usage);
            }
            if (resumed.CallsComplete)
            {
                await CompactAndFoldAsync(messages, observations, iterations, options, Emit, cancellationToken)
                    .ConfigureAwait(false);
            }
        }

        var initialBudget = BudgetSource(options, resources, usage, loopClock);
        if (initialBudget is not null)
        {
            stopReason = "budget";
            budgetSource = initialBudget;
        }
        while (iterations < options.MaxIterations && stopReason != "budget")
        {
            if (BudgetSource(options, resources, usage, loopClock) is { } exhausted)
            {
                stopReason = "budget";
                budgetSource = exhausted;
                break;
            }
            var round = iterations + 1;
            Emit(new RoundStartedEvent(round));
            var candidates = catalog?.VisibleTools() ?? tools;
            var roundTools = await SelectToolsAsync(candidates, round, query, observations, options, cancellationToken)
                .ConfigureAwait(false);
            var request = new LLMRequest
            {
                Messages = messages.ToArray(),
                Tools = roundTools,
                Model = options.Model,
                SystemPrompt = options.SystemPrompt,
                Temperature = options.Temperature,
                MaxOutputTokens = options.MaxOutputTokens,
                ResponseFormat = options.ResponseFormat,
            };
            progress?.Invoke(
                string.IsNullOrWhiteSpace(options.ThinkingMessage) ? "Thinking…" : options.ThinkingMessage,
                ProgressKind.Agent,
                new Dictionary<string, object?> { ["model"] = request.Model ?? options.Model ?? "default" });
            var response = await CompleteAsync(provider, request, options.Stream, round, Emit, cancellationToken)
                .ConfigureAwait(false);
            RecordUsage(response, request.Model, resources, options, usage);
            iterations = round;
            var text = response.Message.Content ?? "";
            if (IsUsableAnswer(text) && !LooksLikeToolMarkup(text))
            {
                lastAssistantText = text;
            }
            var calls = response.ToolCalls;
            logger.LogDebug(
                "llm round completed round={Round} model={Model} finish_reason={FinishReason} tool_calls={ToolCallCount} prompt_tokens={PromptTokens} completion_tokens={CompletionTokens}",
                round, response.Model ?? options.Model, response.FinishReason, calls.Count,
                response.Usage?.PromptTokens, response.Usage?.CompletionTokens);
            Emit(new RoundEndedEvent(round, response.FinishReason, text, calls.Select(call => call.Name).ToArray()));
            messages.Add(response.Message);
            if (calls.Count == 0)
            {
                if (options.AllowClarify &&
                    (TryParseAsk(text, out var askQuestion) ||
                     (executed == 0 && TryDetectClarifyingQuestion(text, out askQuestion))))
                {
                    if (asks >= Math.Max(0, options.MaxAsks))
                    {
                        messages.Add(LLMMessage.User(
                            "You have already asked enough clarifying questions. " +
                            "Answer with what you know or call a tool."));
                        continue;
                    }
                    asks++;
                    Emit(new ClarificationRequestedEvent(round, askQuestion));
                    return new ToolLoopResult
                    {
                        Status = ToolLoopStatus.WaitingForClarification,
                        State = BuildState(messages, observations, null, [], iterations, executed, asks, askQuestion, usage),
                        Observations = observations.ToArray(),
                        StopReason = "waiting_for_clarification",
                        LastAssistantText = lastAssistantText,
                    };
                }
                var missing = options.MandatoryTools?
                    .Where(name => !calledTools.Contains(name)).Distinct(StringComparer.Ordinal).ToArray() ?? [];
                if (missing.Length > 0 && iterations < options.MaxIterations)
                {
                    messages.Add(LLMMessage.User($"You must call {string.Join(", ", missing)} before answering."));
                    continue;
                }
                var final = await FinalTextAsync(text, messages, options, cancellationToken).ConfigureAwait(false);
                var answerText = final ?? text;
                logger.LogInformation(
                    "tool loop completed round={Round} iterations={Iterations} tool_calls={ToolCalls} stop_reason={StopReason}",
                    round, iterations, executed, "completed");
                Emit(new FinalAnswerEvent(answerText, ToolLoopStatus.Completed, "completed",
                    Fallback: final is not null && !string.Equals(answerText, text, StringComparison.Ordinal)));
                return new ToolLoopResult
                {
                    Status = ToolLoopStatus.Completed,
                    State = BuildState(messages, observations, null, [], iterations, executed, asks, usage: usage),
                    Observations = observations.ToArray(),
                    FinalAnswer = answerText,
                    StopReason = final is not null && !string.Equals(answerText, text, StringComparison.Ordinal)
                        ? "fallback" : "completed",
                    LastAssistantText = lastAssistantText,
                };
            }
            Emit(new ToolCallsReadyEvent(round, calls));
            var processed = await ProcessCallsAsync(
                round,
                calls,
                firstDecision: null,
                roundTools,
                messages,
                observations,
                executed,
                options,
                gate,
                resources,
                cancellationToken,
                progress,
                Emit,
                calledTools).ConfigureAwait(false);
            executed = processed.Executed;
            if (processed.CallsComplete)
            {
                await CompactAndFoldAsync(messages, observations, round, options, Emit, cancellationToken)
                    .ConfigureAwait(false);
            }
            if (processed.Waiting is { } waiting)
            {
                return Waiting(messages, observations, waiting.Call, waiting.Remaining, iterations, executed,
                    lastAssistantText, asks, usage);
            }
            if (processed.BudgetExhausted)
            {
                stopReason = "budget";
                budgetSource = ToolLoopBudgetSource.ToolCalls;
                break;
            }
        }

        if (stopReason == "completed")
        {
            stopReason = "max_rounds";
        }
        return await FinishAsync(
            provider,
            messages,
            observations,
            iterations,
            executed,
            lastAssistantText,
            stopReason,
            budgetSource,
            options,
            resources,
            usage,
            Emit,
            cancellationToken,
            asks).ConfigureAwait(false);
    }

    private static async ValueTask<IReadOnlyList<LLMTool>> SelectToolsAsync(
        IReadOnlyList<LLMTool> tools,
        int round,
        string query,
        IReadOnlyList<ToolObservation> observations,
        ToolLoopOptions options,
        CancellationToken cancellationToken)
    {
        if (options.ToolSelector is null)
        {
            return tools;
        }
        var context = new ToolSelectionContext(
            round,
            query,
            observations.ToArray(),
            tools.Select(tool => tool.Name).ToArray());
        var selected = await options.ToolSelector(context, cancellationToken).ConfigureAwait(false);
        return selected ?? tools;
    }

    private static async ValueTask CompactAndFoldAsync(
        List<LLMMessage> messages,
        List<ToolObservation> observations,
        int round,
        ToolLoopOptions options,
        Action<ToolLoopEvent> emit,
        CancellationToken cancellationToken)
    {
        if (options.KeepRecentObservations is { } keepRecent && observations.Count > keepRecent)
        {
            var recent = observations
                .Skip(Math.Max(0, observations.Count - keepRecent))
                .Select(observation => observation.Call.Id)
                .ToHashSet(StringComparer.Ordinal);
            var folded = 0;
            var charsBefore = 0;
            var charsAfter = 0;
            var foldedTools = new HashSet<string>(StringComparer.Ordinal);
            for (var index = 0; index < messages.Count; index++)
            {
                var message = messages[index];
                if (message.Role != LLMRole.Tool ||
                    string.IsNullOrEmpty(message.ToolCallId) ||
                    recent.Contains(message.ToolCallId) ||
                    (message.Content ?? "").StartsWith("[folded ", StringComparison.Ordinal))
                {
                    continue;
                }
                var observation = observations.LastOrDefault(item =>
                    string.Equals(item.Call.Id, message.ToolCallId, StringComparison.Ordinal));
                if (observation is null)
                {
                    continue;
                }
                var content = message.Content ?? "";
                charsBefore += content.Length;
                var source = !string.IsNullOrEmpty(observation.ModelOutput)
                    ? observation.ModelOutput
                    : !string.IsNullOrEmpty(observation.Output) ? observation.Output : observation.Error;
                var excerpt = source.Length > 240 ? source[..240] + "…" : source;
                var replacement = $"[folded {observation.Tool}] {excerpt}";
                charsAfter += replacement.Length;
                messages[index] = message with { Content = replacement };
                folded++;
                foldedTools.Add(observation.Tool);
            }
            if (folded > 0)
            {
                emit(new ObservationsFoldedEvent(round, folded, keepRecent, charsBefore, charsAfter,
                    foldedTools.OrderBy(name => name, StringComparer.Ordinal).ToArray()));
            }
        }
        if (options.CompactHistory is not null)
        {
            var rewritten = await options.CompactHistory(messages.ToArray(), observations.ToArray(), round,
                cancellationToken).ConfigureAwait(false);
            messages.Clear();
            messages.AddRange(rewritten);
        }
    }

    private sealed record ProcessResult(
        int Executed,
        (LLMToolCall Call, IReadOnlyList<LLMToolCall> Remaining)? Waiting,
        bool BudgetExhausted,
        bool CallsComplete);

    private static async Task<ProcessResult> ProcessCallsAsync(
        int round,
        IReadOnlyList<LLMToolCall> calls,
        ToolApprovalOutcome? firstDecision,
        IReadOnlyList<LLMTool> tools,
        List<LLMMessage> messages,
        List<ToolObservation> observations,
        int executed,
        ToolLoopOptions options,
        IToolApprovalGate? gate,
        RuntimeResources resources,
        CancellationToken cancellationToken,
        Action<string, ProgressKind, IReadOnlyDictionary<string, object?>?>? progress,
        Action<ToolLoopEvent> emit,
        HashSet<string> calledTools)
    {
        var logger = ReactifactLog.CreateLogger(resources, "Reactifact.AI.ToolLoop");
        for (var index = 0; index < calls.Count; index++)
        {
            var call = calls[index];
            var tool = tools.FirstOrDefault(candidate =>
                string.Equals(candidate.Name, call.Name, StringComparison.Ordinal));
            if (tool is null)
            {
                var missing = new ToolObservation
                {
                    Call = call,
                    Output = $"error: tool '{call.Name}' not found",
                    ModelOutput = $"error: tool '{call.Name}' not found",
                    Error = $"tool '{call.Name}' not found",
                };
                logger.LogWarning("unknown tool requested tool={Tool} round={Round}", call.Name, round);
                AddObservation(messages, observations, missing, options, round, emit, options.OnToolResult);
                continue;
            }
            try
            {
                resources.RequireAuthorized("execute", tool.Name);
            }
            catch (AuthorizationError ex)
            {
                logger.LogWarning(
                    "tool authorization denied tool={Tool} principal={Principal}",
                    tool.Name, ex.Principal?.Id ?? "anonymous");
                throw;
            }
            var blocked = await EvaluateBlockAsync(tool, call, options, cancellationToken).ConfigureAwait(false);
            if (blocked is not null)
            {
                logger.LogWarning("tool call blocked tool={Tool} reason={Reason}", tool.Name, blocked);
                var blockedObservation = new ToolObservation
                {
                    Call = call,
                    Output = "TOOL_BLOCKED: " + blocked,
                    ModelOutput = "TOOL_BLOCKED: " + blocked,
                    Error = blocked,
                };
                AddObservation(messages, observations, blockedObservation, options, round, emit, options.OnToolResult);
                continue;
            }
            if (tool.RequiresApproval || tool.Destructive)
            {
                var decision = index == 0 && firstDecision is not null
                    ? firstDecision.Value
                    : gate is null
                        ? ToolApprovalOutcome.Pending
                        : await gate.DecideAsync(tool, call, cancellationToken).ConfigureAwait(false);
                if (decision == ToolApprovalOutcome.Pending)
                {
                    logger.LogInformation("tool approval requested tool={Tool} group={Group} destructive={Destructive}",
                        tool.Name, tool.Group, tool.Destructive);
                    progress?.Invoke(
                        FormatProgress(options.WaitingForApprovalMessage, call.Name, call.ArgumentsJson)
                            ?? $"Waiting for approval: {call.Name}",
                        ProgressKind.Status,
                        new Dictionary<string, object?>
                        {
                            ["tool"] = call.Name,
                            ["group"] = tool.Group,
                            ["destructive"] = tool.Destructive,
                            ["requiresApproval"] = tool.RequiresApproval,
                        });
                    var remaining = calls.Skip(index + 1).ToArray();
                    return new ProcessResult(executed, (call, remaining), false, false);
                }
                if (decision == ToolApprovalOutcome.Denied)
                {
                    logger.LogWarning("tool approval denied tool={Tool}", tool.Name);
                    var denied = new ToolObservation
                    {
                        Call = call,
                        Output = "approval denied",
                        ModelOutput = "approval denied",
                        Error = "approval denied",
                    };
                    AddObservation(messages, observations, denied, options, round, emit, options.OnToolResult);
                    continue;
                }
            }
            if (executed >= options.MaxToolCalls)
            {
                logger.LogWarning(
                    "tool call budget exhausted executed={Executed} max_tool_calls={MaxToolCalls}",
                    executed, options.MaxToolCalls);
                for (var skippedIndex = index; skippedIndex < calls.Count; skippedIndex++)
                {
                    var skippedCall = calls[skippedIndex];
                    var skipped = new ToolObservation
                    {
                        Call = skippedCall,
                        Output = "tool-call budget exhausted; answer from the data already gathered",
                        ModelOutput = "tool-call budget exhausted; answer from the data already gathered",
                        Error = "tool-call budget exhausted; answer from the data already gathered",
                    };
                    AddObservation(messages, observations, skipped, options, round, emit, options.OnToolResult);
                }
                return new ProcessResult(executed, null, true, false);
            }
            logger.LogDebug("tool call started round={Round} tool={Tool} group={Group}",
                round, tool.Name, tool.Group);
            emit(new ToolCallStartedEvent(round, call, tool.Name));
            progress?.Invoke(
                FormatProgress(tool.Progress, tool.Name, call.ArgumentsJson)
                    ?? FormatProgress(options.RunningToolMessage, tool.Name, call.ArgumentsJson)
                    ?? $"Running tool '{tool.Name}'…",
                ProgressKind.Tool,
                new Dictionary<string, object?>
                {
                    ["tool"] = tool.Name,
                    ["group"] = tool.Group,
                    ["destructive"] = tool.Destructive,
                    ["requiresApproval"] = tool.RequiresApproval,
                });
            var observation = await ExecuteToolWithRetryAsync(tool, call, resources, options, cancellationToken)
                .ConfigureAwait(false);
            observation = Sanitize(observation, tool, options);
            if ((tool.MaxObservationChars ?? options.MaxObservationChars) is { } maxChars &&
                observation.ModelOutput.Length > maxChars)
            {
                observation = observation with { ModelOutput = observation.ModelOutput[..maxChars] + "…" };
            }
            logger.LogDebug(
                "tool call completed round={Round} tool={Tool} ok={Ok} attempts={Attempts} output_chars={OutputChars}",
                round, observation.Tool, observation.Ok, observation.Attempts, observation.Output.Length);
            AddObservation(messages, observations, observation, options, round, emit, options.OnToolResult);
            calledTools.Add(call.Name);
            executed += observation.Attempts;
        }
        return new ProcessResult(executed, null, false, true);
    }

    private static void AddObservation(
        List<LLMMessage> messages,
        List<ToolObservation> observations,
        ToolObservation observation,
        ToolLoopOptions options,
        int round,
        Action<ToolLoopEvent> emit,
        Action<ToolObservation>? onToolResult)
    {
        _ = options;
        observations.Add(observation);
        onToolResult?.Invoke(observation);
        var content = observation.Ok ? observation.ModelOutput : observation.Output;
        messages.Add(LLMMessage.ToolResult(observation.Call.Id, observation.Call.Name, content));
        emit(new ToolResultReadyEvent(round, observation.Call.Id, observation.Tool, observation.Ok,
            observation.ModelOutput.Length, observation.Ok ? null : observation.Error));
    }

    private static async ValueTask<string?> EvaluateBlockAsync(
        LLMTool tool,
        LLMToolCall call,
        ToolLoopOptions options,
        CancellationToken cancellationToken)
    {
        if (options.ToolPolicy is { } policy)
        {
            var decision = await policy.EvaluateAsync(tool, call, cancellationToken).ConfigureAwait(false);
            if (!decision.Allowed)
            {
                var label = string.IsNullOrWhiteSpace(decision.Code) ? decision.Action.ToString() : decision.Code;
                var reason = string.IsNullOrWhiteSpace(decision.Reason)
                    ? $"tool '{tool.Name}' blocked by policy"
                    : decision.Reason;
                return $"{label}: {reason}";
            }
        }
        if (options.GuardTool is { } guard)
        {
            var reason = await guard(tool, call, cancellationToken).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(reason))
            {
                return reason;
            }
        }
        return null;
    }


    private static string? FormatProgress(string? template, string toolName, string? argumentsJson)
    {
        if (string.IsNullOrWhiteSpace(template))
        {
            return null;
        }
        var result = template.Replace("{tool}", toolName, StringComparison.Ordinal);
        if (!string.IsNullOrWhiteSpace(argumentsJson))
        {
            try
            {
                using var document = JsonDocument.Parse(argumentsJson);
                if (document.RootElement.ValueKind == JsonValueKind.Object)
                {
                    foreach (var property in document.RootElement.EnumerateObject())
                    {
                        var value = property.Value.ValueKind switch
                        {
                            JsonValueKind.String => property.Value.GetString() ?? "",
                            JsonValueKind.Null or JsonValueKind.Undefined => "",
                            _ => property.Value.ToString(),
                        };
                        result = result.Replace("{" + property.Name + "}", value, StringComparison.Ordinal);
                    }
                }
            }
            catch (JsonException)
            {
                // Malformed arguments keep only {tool} substitutions.
            }
        }
        return result;
    }
}
