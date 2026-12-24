using Microsoft.Extensions.Logging;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;

namespace Reactifact.AI;

/// <summary>
/// Framework-owned agent tool loop over <see cref="ILLMProvider"/> and
/// <see cref="LLMTool"/>: calls the model, executes requested tools, feeds
/// results back and repeats until a final answer, an approval pause or a
/// budget limit. Approval pauses are resumable through <see cref="ResumeAsync"/>.
/// </summary>
public static class ToolLoop
{
    /// <summary>Runs a new tool loop starting from the supplied transcript.</summary>
    public static Task<ToolLoopResult> RunAsync(
        ILLMProvider provider,
        IReadOnlyList<LLMMessage> messages,
        IReadOnlyList<LLMTool> tools,
        ToolLoopOptions? options = null,
        IToolApprovalGate? approvalGate = null,
        RuntimeResources? resources = null,
        CancellationToken cancellationToken = default,
        Action<string, ProgressKind, IReadOnlyDictionary<string, object?>?>? progress = null,
        Action<ToolLoopEvent>? onEvent = null) =>
        DriveAsync(
            provider,
            tools,
            new ToolLoopState { Messages = messages.ToArray() },
            pendingDecision: null,
            options ?? new ToolLoopOptions(),
            approvalGate,
            resources ?? new RuntimeResources(),
            cancellationToken,
            progress,
            onEvent);

    /// <summary>Resumes a loop paused in <see cref="ToolLoopStatus.WaitingForApproval"/> with an approval decision.</summary>
    public static Task<ToolLoopResult> ResumeAsync(
        ILLMProvider provider,
        IReadOnlyList<LLMTool> tools,
        ToolLoopState state,
        ToolApprovalOutcome decision,
        ToolLoopOptions? options = null,
        IToolApprovalGate? approvalGate = null,
        RuntimeResources? resources = null,
        CancellationToken cancellationToken = default,
        Action<string, ProgressKind, IReadOnlyDictionary<string, object?>?>? progress = null,
        Action<ToolLoopEvent>? onEvent = null)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (state.PendingCall is null)
        {
            throw new InvalidOperationException("tool loop state has no pending approval");
        }
        if (decision == ToolApprovalOutcome.Pending)
        {
            return Task.FromResult(new ToolLoopResult { Status = ToolLoopStatus.WaitingForApproval, State = state });
        }
        return DriveAsync(
            provider,
            tools,
            state,
            decision,
            options ?? new ToolLoopOptions(),
            approvalGate,
            resources ?? new RuntimeResources(),
            cancellationToken,
            progress,
            onEvent);
    }

    /// <summary>
    /// Resumes a loop paused in <see cref="ToolLoopStatus.WaitingForClarification"/>
    /// with the human's answer text.
    /// </summary>
    public static Task<ToolLoopResult> ResumeClarificationAsync(
        ILLMProvider provider,
        IReadOnlyList<LLMTool> tools,
        ToolLoopState state,
        string answer,
        ToolLoopOptions? options = null,
        IToolApprovalGate? approvalGate = null,
        RuntimeResources? resources = null,
        CancellationToken cancellationToken = default,
        Action<string, ProgressKind, IReadOnlyDictionary<string, object?>?>? progress = null,
        Action<ToolLoopEvent>? onEvent = null)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentException.ThrowIfNullOrWhiteSpace(answer);
        if (state.PendingQuestionText is null)
        {
            throw new InvalidOperationException("tool loop state has no pending clarification");
        }
        var messages = new List<LLMMessage>(state.Messages) { LLMMessage.User(answer.Trim()) };
        var resumed = state with
        {
            Messages = messages.ToArray(),
            PendingQuestionText = null,
        };
        return DriveAsync(
            provider,
            tools,
            resumed,
            pendingDecision: null,
            options ?? new ToolLoopOptions(),
            approvalGate,
            resources ?? new RuntimeResources(),
            cancellationToken,
            progress,
            onEvent);
    }

    /// <summary>
    /// Runs a loop and yields typed lifecycle events live as they are emitted.
    /// The sequence completes after <see cref="FinalAnswerEvent"/>.
    /// </summary>
    public static async IAsyncEnumerable<ToolLoopEvent> RunEventsAsync(
        ILLMProvider provider,
        IReadOnlyList<LLMMessage> messages,
        IReadOnlyList<LLMTool> tools,
        ToolLoopOptions? options = null,
        IToolApprovalGate? approvalGate = null,
        RuntimeResources? resources = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var channel = Channel.CreateUnbounded<ToolLoopEvent>(new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = false,
            AllowSynchronousContinuations = false,
        });
        var run = Task.Run(async () =>
        {
            try
            {
                await RunAsync(
                    provider,
                    messages,
                    tools,
                    options,
                    approvalGate,
                    resources,
                    cancellationToken,
                    progress: null,
                    onEvent: item => channel.Writer.TryWrite(item)).ConfigureAwait(false);
            }
            finally
            {
                channel.Writer.TryComplete();
            }
        }, CancellationToken.None);
        await foreach (var item in channel.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
        {
            yield return item;
        }
        await run.ConfigureAwait(false);
    }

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
            progress?.Invoke($"Resuming tool '{pending.Name}'…", ProgressKind.Tool,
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
            progress?.Invoke("Thinking…", ProgressKind.Agent,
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
                    progress?.Invoke($"Waiting for approval: {call.Name}",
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
            progress?.Invoke($"Running tool '{tool.Name}'…", ProgressKind.Tool,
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
            if (options.MaxObservationChars is { } maxChars && observation.ModelOutput.Length > maxChars)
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

    private static async Task<ToolObservation> ExecuteToolWithRetryAsync(
        LLMTool tool,
        LLMToolCall call,
        RuntimeResources resources,
        ToolLoopOptions options,
        CancellationToken cancellationToken)
    {
        var maxAttempts = options.RetryToolErrors ? options.ToolRetryAttempts : 1;
        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            var observation = await ExecuteToolAsync(tool, call, resources, cancellationToken).ConfigureAwait(false);
            observation = observation with { Attempts = attempt };
            if (observation.Ok || attempt >= maxAttempts)
            {
                if (!observation.Ok && maxAttempts > 1)
                {
                    ReactifactLog.CreateLogger(resources, "Reactifact.AI.ToolLoop").LogDebug(
                        "tool call failed tool={Tool} attempt={Attempt} max_attempts={MaxAttempts}",
                        tool.Name, attempt, maxAttempts);
                }
                return observation;
            }
            ReactifactLog.CreateLogger(resources, "Reactifact.AI.ToolLoop").LogDebug(
                "tool call retrying tool={Tool} attempt={Attempt} max_attempts={MaxAttempts}",
                tool.Name, attempt, maxAttempts);
            if (options.ToolRetryDelay > TimeSpan.Zero)
            {
                var backoff = TimeSpan.FromTicks(options.ToolRetryDelay.Ticks * (1L << (attempt - 1)));
                await Task.Delay(backoff, cancellationToken).ConfigureAwait(false);
            }
        }
        throw new InvalidOperationException("unreachable");
    }

    private static ToolObservation Sanitize(
        ToolObservation observation,
        LLMTool tool,
        ToolLoopOptions options)
    {
        if (options.RedactToolOutput is null)
        {
            return observation;
        }
        return observation with
        {
            Output = options.RedactToolOutput(tool, observation.Call, observation.Output),
            ModelOutput = options.RedactToolOutput(tool, observation.Call, observation.ModelOutput),
            Error = options.RedactToolOutput(tool, observation.Call, observation.Error),
        };
    }

    private static async Task<ToolObservation> ExecuteToolAsync(
        LLMTool tool,
        LLMToolCall call,
        RuntimeResources resources,
        CancellationToken cancellationToken)
    {
        using var activity = ReactifactTelemetry.Source.StartActivity("reactifact.tool");
        activity?.SetTag("reactifact.tool.name", tool.Name);
        if (tool.Group is not null)
        {
            activity?.SetTag("reactifact.tool.group", tool.Group);
        }
        activity?.SetTag("reactifact.tool.destructive", tool.Destructive);
        activity?.SetTag("reactifact.tool.requires_approval", tool.RequiresApproval);
        var watch = Stopwatch.StartNew();
        try
        {
            var result = await tool.Handler(
                call.ArgumentsJson,
                new ToolInvocationContext(resources, call.Id),
                cancellationToken).ConfigureAwait(false);
            var content = result as string ?? JsonSerializer.Serialize(result, JsonDefaults.Options);
            activity?.SetTag("reactifact.tool.succeeded", true);
            ReactifactTelemetry.RecordToolCall(
                tool.Name, tool.Group, tool.Destructive, tool.RequiresApproval, true, watch.Elapsed.TotalMilliseconds,
                arguments: call.ArgumentsJson, output: content);
            return new ToolObservation { Call = call, Output = content, ModelOutput = content };
        }
        catch (Exception ex)
        {
            activity?.SetTag("reactifact.tool.succeeded", false);
            activity?.SetStatus(ActivityStatusCode.Error, ex.Message);
            ReactifactTelemetry.RecordToolCall(
                tool.Name, tool.Group, tool.Destructive, tool.RequiresApproval, false,
                watch.Elapsed.TotalMilliseconds, ex.Message,
                arguments: call.ArgumentsJson);
            return new ToolObservation
            {
                Call = call,
                Output = "error: " + ex.Message,
                ModelOutput = "error: " + ex.Message,
                Error = ex.Message,
            };
        }
    }

    private static async Task<LLMResponse> CompleteAsync(
        ILLMProvider provider,
        LLMRequest request,
        bool stream,
        int round,
        Action<ToolLoopEvent> emit,
        CancellationToken cancellationToken)
    {
        if (!stream)
        {
            return await CompleteNonStreamingAsync(provider, request, cancellationToken).ConfigureAwait(false);
        }
        using var activity = ReactifactTelemetry.Source.StartActivity("reactifact.llm");
        var startedAt = DateTimeOffset.UtcNow;
        var watch = Stopwatch.StartNew();
        var traceMessages = request.Messages.Select(message => new LlmMessageTrace(
            message.Role.ToString().ToLowerInvariant(),
            message.Content,
            message.Name,
            message.ToolCallId)).ToArray();
        var traceTools = request.Tools.Select(tool => tool.Name).ToArray();
        var text = new StringBuilder();
        var reasoning = new StringBuilder();
        var calls = new List<LLMToolCall>();
        LLMUsage? usage = null;
        try
        {
            await foreach (var item in provider.StreamAsync(request, cancellationToken).ConfigureAwait(false))
            {
                if (!string.IsNullOrEmpty(item.Text))
                {
                    text.Append(item.Text);
                    emit(new TextDeltaEvent(round, item.Text));
                }
                if (!string.IsNullOrEmpty(item.Reasoning))
                {
                    reasoning.Append(item.Reasoning);
                    emit(new ReasoningDeltaEvent(round, item.Reasoning));
                }
                if (item.ToolCall is not null)
                {
                    calls.Add(item.ToolCall);
                    emit(new ToolCallDeltaEvent(round, calls.Count - 1, item.ToolCall.Id, item.ToolCall,
                        item.ToolCall.ArgumentsJson));
                }
                if (item.Usage is not null)
                {
                    usage = item.Usage;
                }
            }
            var response = new LLMResponse
            {
                Message = LLMMessage.Assistant(
                    text.Length > 0 ? text.ToString() : null,
                    calls.Count > 0 ? calls : null),
                Model = request.Model,
                Usage = usage,
                FinishReason = calls.Count > 0 ? "tool_calls" : "stop",
                Reasoning = reasoning.Length > 0 ? reasoning.ToString() : null,
            };
            activity?.SetTag("reactifact.llm.model", response.Model);
            activity?.SetTag("reactifact.llm.succeeded", true);
            if (provider is not TracingLLMProvider)
            {
                ReactifactTelemetry.RecordLlmCall(
                    response.Model,
                    response.Usage?.PromptTokens,
                    response.Usage?.CompletionTokens,
                    true,
                    watch.Elapsed.TotalMilliseconds,
                    provider: provider.GetType().Name,
                    response: response.Message.Content,
                    messages: traceMessages,
                    availableTools: traceTools,
                    toolCalls: calls.Select(call => new LlmToolCallTrace(
                        call.Id, call.Name, call.ArgumentsJson)).ToArray(),
                    reasoning: response.Reasoning,
                    startedAt: startedAt);
            }
            return response;
        }
        catch (Exception ex)
        {
            activity?.SetTag("reactifact.llm.succeeded", false);
            activity?.SetStatus(ActivityStatusCode.Error, ex.Message);
            if (provider is not TracingLLMProvider)
            {
                ReactifactTelemetry.RecordLlmCall(
                    request.Model, null, null, false, watch.Elapsed.TotalMilliseconds, ex.Message,
                    messages: traceMessages, availableTools: traceTools, startedAt: startedAt);
            }
            throw;
        }
    }

    private static async Task<LLMResponse> CompleteNonStreamingAsync(
        ILLMProvider provider,
        LLMRequest request,
        CancellationToken cancellationToken)
    {
        using var activity = ReactifactTelemetry.Source.StartActivity("reactifact.llm");
        var startedAt = DateTimeOffset.UtcNow;
        var watch = Stopwatch.StartNew();
        var messages = request.Messages.Select(message => new LlmMessageTrace(
            message.Role.ToString().ToLowerInvariant(),
            message.Content,
            message.Name,
            message.ToolCallId)).ToArray();
        var tools = request.Tools.Select(tool => tool.Name).ToArray();
        try
        {
            var response = await provider.CompleteAsync(request, cancellationToken).ConfigureAwait(false);
            var model = response.Model ?? request.Model;
            activity?.SetTag("reactifact.llm.model", model);
            activity?.SetTag("reactifact.llm.succeeded", true);
            if (provider is not TracingLLMProvider)
            {
                ReactifactTelemetry.RecordLlmCall(
                    model,
                    response.Usage?.PromptTokens,
                    response.Usage?.CompletionTokens,
                    true,
                    watch.Elapsed.TotalMilliseconds,
                    provider: provider.GetType().Name,
                    response: response.Message.Content,
                    messages: messages,
                    availableTools: tools,
                    toolCalls: response.ToolCalls.Select(call => new LlmToolCallTrace(
                        call.Id, call.Name, call.ArgumentsJson)).ToArray(),
                    reasoning: response.Reasoning,
                    startedAt: startedAt);
            }
            return response;
        }
        catch (Exception ex)
        {
            activity?.SetTag("reactifact.llm.succeeded", false);
            activity?.SetStatus(ActivityStatusCode.Error, ex.Message);
            if (provider is not TracingLLMProvider)
            {
                ReactifactTelemetry.RecordLlmCall(
                    request.Model, null, null, false, watch.Elapsed.TotalMilliseconds, ex.Message,
                    messages: messages, availableTools: tools, startedAt: startedAt);
            }
            throw;
        }
    }

    private static async Task<ToolLoopResult> FinishAsync(
        ILLMProvider provider,
        List<LLMMessage> messages,
        List<ToolObservation> observations,
        int iterations,
        int executed,
        string lastAssistantText,
        string stopReason,
        ToolLoopBudgetSource? budgetSource,
        ToolLoopOptions options,
        RuntimeResources resources,
        ToolUsage usage,
        Action<ToolLoopEvent> emit,
        CancellationToken cancellationToken,
        int asks = 0)
    {
        if (stopReason == "budget" && options.FinalAnswerOnBudget != ToolLoopFinalAnswerMode.Always)
        {
            var text = options.FinalAnswerOnBudget == ToolLoopFinalAnswerMode.LastText
                ? lastAssistantText
                : "";
            var error = options.FinalAnswerOnBudget == ToolLoopFinalAnswerMode.LastText &&
                        !string.IsNullOrWhiteSpace(text)
                ? null
                : "budget exhausted before final answer";
            var status = budgetSource == ToolLoopBudgetSource.ToolCalls
                ? ToolLoopStatus.MaxToolCallsExceeded
                : ToolLoopStatus.BudgetExceeded;
            emit(new FinalAnswerEvent(text, status, "budget", budgetSource, Budget: true));
            return new ToolLoopResult
            {
                Status = status,
                State = BuildState(messages, observations, null, [], iterations, executed, asks, usage: usage),
                Observations = observations.ToArray(),
                StopReason = "budget",
                BudgetSource = budgetSource,
                LastAssistantText = lastAssistantText,
                Error = error,
            };
        }
        var request = new LLMRequest
        {
            Messages = messages.ToArray(),
            Tools = [],
            Model = options.Model,
            SystemPrompt = options.SystemPrompt,
            Temperature = options.Temperature,
            MaxOutputTokens = options.MaxOutputTokens,
            ResponseFormat = options.ResponseFormat,
        };
        var response = await CompleteAsync(provider, request, options.Stream, iterations + 1, emit, cancellationToken)
            .ConfigureAwait(false);
        RecordUsage(response, request.Model, resources, options, usage);
        messages.Add(response.Message);
        var rawText = response.Message.Content ?? "";
        if (options.AllowClarify && TryParseAsk(rawText, out var finishQuestion) &&
            asks < Math.Max(0, options.MaxAsks))
        {
            asks++;
            emit(new ClarificationRequestedEvent(iterations + 1, finishQuestion));
            return new ToolLoopResult
            {
                Status = ToolLoopStatus.WaitingForClarification,
                State = BuildState(messages, observations, null, [], iterations, executed, asks, finishQuestion, usage),
                Observations = observations.ToArray(),
                StopReason = "waiting_for_clarification",
                LastAssistantText = lastAssistantText,
            };
        }
        var fallbackText = await FinalTextAsync(rawText, messages, options, cancellationToken).ConfigureAwait(false);
        var finalText = fallbackText ?? rawText;
        if (IsUsableAnswer(finalText) && !LooksLikeToolMarkup(finalText))
        {
            lastAssistantText = finalText;
        }
        var usedFallback = fallbackText is not null && !string.Equals(finalText, rawText, StringComparison.Ordinal);
        if (usedFallback)
        {
            stopReason = "fallback";
        }
        var stopStatus = stopReason != "budget"
            ? ToolLoopStatus.MaxIterationsExceeded
            : budgetSource == ToolLoopBudgetSource.ToolCalls
                ? ToolLoopStatus.MaxToolCallsExceeded
                : ToolLoopStatus.BudgetExceeded;
        emit(new FinalAnswerEvent(finalText, stopStatus, stopReason, budgetSource,
            Fallback: usedFallback, Budget: stopReason == "budget"));
        return new ToolLoopResult
        {
            Status = stopStatus,
            State = BuildState(messages, observations, null, [], iterations, executed, asks, usage: usage),
            Observations = observations.ToArray(),
            FinalAnswer = finalText,
            StopReason = stopReason,
            BudgetSource = budgetSource,
            LastAssistantText = lastAssistantText,
        };
    }

    private static ToolLoopState BuildState(
        List<LLMMessage> messages,
        List<ToolObservation> observations,
        LLMToolCall? pending,
        IReadOnlyList<LLMToolCall> remaining,
        int iterations,
        int executed,
        int asks = 0,
        string? pendingQuestion = null,
        ToolUsage? usage = null) => new()
        {
            Messages = messages.ToArray(),
            Observations = observations.ToArray(),
            PendingCall = pending,
            PendingRemaining = remaining,
            Iterations = iterations,
            ToolCallsExecuted = executed,
            Asks = asks,
            PendingQuestionText = pendingQuestion,
            PromptTokens = usage?.Prompt ?? 0,
            CompletionTokens = usage?.Completion ?? 0,
            Cost = usage?.Cost ?? 0.0,
        };

    private static ToolLoopResult Waiting(
        List<LLMMessage> messages,
        List<ToolObservation> observations,
        LLMToolCall pending,
        IReadOnlyList<LLMToolCall> remaining,
        int iterations,
        int executed,
        string lastAssistantText,
        int asks = 0,
        ToolUsage? usage = null) => new()
        {
            Status = ToolLoopStatus.WaitingForApproval,
            State = BuildState(messages, observations, pending, remaining, iterations, executed, asks, usage: usage),
            Observations = observations.ToArray(),
            StopReason = "waiting_for_approval",
            LastAssistantText = lastAssistantText,
        };

    private sealed class ToolUsage
    {
        public ToolUsage(long prompt, long completion, double cost)
        {
            Prompt = prompt;
            Completion = completion;
            Cost = cost;
        }

        public long Prompt { get; set; }
        public long Completion { get; set; }
        public double Cost { get; set; }
        public long Total => Prompt + Completion;
    }

    private static ToolLoopBudgetSource? BudgetSource(
        ToolLoopOptions options,
        RuntimeResources resources,
        ToolUsage usage,
        Stopwatch elapsed)
    {
        var budget = options.Budget ?? resources.Budget;
        if (budget is null)
        {
            return null;
        }
        if (budget.MaxDuration is { } duration && elapsed.Elapsed >= duration)
        {
            return ToolLoopBudgetSource.Seconds;
        }
        if (budget.MaxTokens is { } maxTokens && usage.Total >= maxTokens)
        {
            return ToolLoopBudgetSource.Tokens;
        }
        if (budget.MaxCost is { } maxCost && usage.Cost >= maxCost)
        {
            return ToolLoopBudgetSource.Cost;
        }
        return null;
    }

    private static void RecordUsage(
        LLMResponse response,
        string? requestModel,
        RuntimeResources resources,
        ToolLoopOptions options,
        ToolUsage usage)
    {
        var prompt = response.Usage?.PromptTokens ?? 0;
        var completion = response.Usage?.CompletionTokens ?? 0;
        var model = response.Model ?? requestModel ?? options.Model ?? "";
        var pricer = options.Pricer ?? resources.Pricer;
        var cost = pricer is not null ? Pricing.CostOf(pricer, model, prompt, completion) : 0.0;
        usage.Prompt += prompt;
        usage.Completion += completion;
        usage.Cost += cost;
        if (resources.UsageTracker is null)
        {
            resources.UsageTracker = new UsageTracker();
        }
        resources.UsageTracker.Record(prompt, completion, cost, calls: 1);
        var quota = resources.Quota;
        if (quota is not null)
        {
            quota.Record(options.QuotaKey ?? resources.QuotaKey(), tokens: prompt + completion, cost: cost, calls: 1);
        }
    }

    private static async ValueTask<string?> FinalTextAsync(
        string text,
        IReadOnlyList<LLMMessage> messages,
        ToolLoopOptions options,
        CancellationToken cancellationToken)
    {
        if (!LooksLikeToolMarkup(text))
        {
            return null;
        }
        if (options.Fallback is not null)
        {
            var fallback = await options.Fallback(messages, text, cancellationToken).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(fallback) && !LooksLikeToolMarkup(fallback))
            {
                return fallback;
            }
        }
        return "";
    }

    private static bool LooksLikeToolMarkup(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }
        if (text.Contains("<tool_call", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("</tool_call>", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("DSML", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("invoke name=", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("parameter name=", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        return text.Contains("<|", StringComparison.Ordinal) || text.Contains("<｜", StringComparison.Ordinal);
    }

    private static bool IsUsableAnswer(string? text) => !string.IsNullOrWhiteSpace(text);

    private static bool TryDetectClarifyingQuestion(string? text, out string question)
    {
        question = "";
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }
        var trimmed = text.Trim();
        if (!trimmed.Contains('?', StringComparison.Ordinal) ||
            trimmed.StartsWith('{') ||
            trimmed.Contains("```", StringComparison.Ordinal))
        {
            return false;
        }
        question = trimmed;
        return true;
    }

    private static bool TryParseAsk(string? text, out string question)
    {
        question = "";
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }
        var trimmed = text.Trim();
        if (trimmed.StartsWith("```", StringComparison.Ordinal))
        {
            var firstLineEnd = trimmed.IndexOf('\n');
            if (firstLineEnd >= 0)
            {
                trimmed = trimmed[(firstLineEnd + 1)..];
            }
            var fence = trimmed.LastIndexOf("```", StringComparison.Ordinal);
            if (fence >= 0)
            {
                trimmed = trimmed[..fence];
            }
            trimmed = trimmed.Trim();
        }
        var start = trimmed.IndexOf('{');
        var end = trimmed.LastIndexOf('}');
        if (start < 0 || end <= start)
        {
            return false;
        }
        var json = trimmed[start..(end + 1)];
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("type", out var type) ||
                !string.Equals(type.GetString(), "ask", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
            if (root.TryGetProperty("text", out var textValue) && textValue.ValueKind == JsonValueKind.String)
            {
                question = (textValue.GetString() ?? "").Trim();
            }
            else if (root.TryGetProperty("question", out var questionValue) &&
                     questionValue.ValueKind == JsonValueKind.String)
            {
                question = (questionValue.GetString() ?? "").Trim();
            }
            if (question.Length == 0 && root.TryGetProperty("message", out var messageValue) &&
                messageValue.ValueKind == JsonValueKind.String)
            {
                question = (messageValue.GetString() ?? "").Trim();
            }
            return question.Length > 0;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
