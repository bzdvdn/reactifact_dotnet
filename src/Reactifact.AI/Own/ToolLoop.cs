using System.Diagnostics;
using System.Text.Json;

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
        Action<string, ProgressKind, IReadOnlyDictionary<string, object?>?>? progress = null) =>
        DriveAsync(
            provider,
            tools,
            new ToolLoopState { Messages = messages.ToArray() },
            pendingDecision: null,
            options ?? new ToolLoopOptions(),
            approvalGate,
            resources ?? new RuntimeResources(),
            cancellationToken,
            progress);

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
        Action<string, ProgressKind, IReadOnlyDictionary<string, object?>?>? progress = null)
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
            progress);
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
        Action<string, ProgressKind, IReadOnlyDictionary<string, object?>?>? progress)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(tools);
        if (options.MaxIterations < 1 || options.MaxToolCalls < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "loop limits must be positive");
        }
        var messages = new List<LLMMessage>(state.Messages);
        var iterations = state.Iterations;
        var executed = state.ToolCallsExecuted;

        if (pendingDecision is not null && state.PendingCall is { } pending)
        {
            progress?.Invoke($"Resuming tool '{pending.Name}'…", ProgressKind.Tool,
                new Dictionary<string, object?> { ["tool"] = pending.Name, ["resuming"] = true });
            var calls = new List<LLMToolCall> { pending };
            calls.AddRange(state.PendingRemaining);
            var resumed = await ProcessCallsAsync(
                calls, pendingDecision, tools, messages, executed, options.MaxToolCalls,
                gate, resources, cancellationToken, progress).ConfigureAwait(false);
            executed = resumed.Executed;
            if (resumed.Waiting is { } waiting)
            {
                return Waiting(messages, waiting.Call, waiting.Remaining, iterations, executed);
            }
            if (resumed.LimitReached)
            {
                return LimitReached(messages, iterations, executed);
            }
        }

        while (iterations < options.MaxIterations)
        {
            var request = new LLMRequest
            {
                Messages = messages.ToArray(),
                Tools = tools,
                Model = options.Model,
                SystemPrompt = options.SystemPrompt,
                Temperature = options.Temperature,
                MaxOutputTokens = options.MaxOutputTokens,
            };
            progress?.Invoke("Thinking…", ProgressKind.Agent,
                new Dictionary<string, object?> { ["model"] = request.Model ?? options.Model ?? "default" });
            var response = await CompleteAsync(provider, request, cancellationToken).ConfigureAwait(false);
            iterations++;
            messages.Add(response.Message);
            if (response.ToolCalls.Count == 0)
            {
                return Completed(messages, iterations, executed);
            }
            var processed = await ProcessCallsAsync(
                response.ToolCalls, null, tools, messages, executed, options.MaxToolCalls,
                gate, resources, cancellationToken, progress).ConfigureAwait(false);
            executed = processed.Executed;
            if (processed.Waiting is { } waiting)
            {
                return Waiting(messages, waiting.Call, waiting.Remaining, iterations, executed);
            }
            if (processed.LimitReached)
            {
                return LimitReached(messages, iterations, executed);
            }
        }
        return new ToolLoopResult
        {
            Status = ToolLoopStatus.MaxIterationsExceeded,
            State = new ToolLoopState
            {
                Messages = messages.ToArray(),
                Iterations = iterations,
                ToolCallsExecuted = executed,
            },
        };
    }

    private static async Task<(int Executed, (LLMToolCall Call, IReadOnlyList<LLMToolCall> Remaining)? Waiting, bool LimitReached)>
        ProcessCallsAsync(
            IReadOnlyList<LLMToolCall> calls,
            ToolApprovalOutcome? firstDecision,
            IReadOnlyList<LLMTool> tools,
            List<LLMMessage> messages,
            int executed,
            int maxToolCalls,
            IToolApprovalGate? gate,
            RuntimeResources resources,
            CancellationToken cancellationToken,
            Action<string, ProgressKind, IReadOnlyDictionary<string, object?>?>? progress)
    {
        for (var index = 0; index < calls.Count; index++)
        {
            var call = calls[index];
            var tool = tools.FirstOrDefault(candidate =>
                string.Equals(candidate.Name, call.Name, StringComparison.Ordinal));
            if (tool is null)
            {
                messages.Add(LLMMessage.ToolResult(call.Id, call.Name, $"error: tool '{call.Name}' not found"));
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
                    progress?.Invoke($"Waiting for approval: {call.Name}",
                        ProgressKind.Status,
                        new Dictionary<string, object?>
                        {
                            ["tool"] = call.Name,
                            ["group"] = tool.Group,
                            ["destructive"] = tool.Destructive,
                            ["requiresApproval"] = tool.RequiresApproval,
                        });
                    return (executed, (call, calls.Skip(index + 1).ToArray()), false);
                }
                if (decision == ToolApprovalOutcome.Denied)
                {
                    messages.Add(LLMMessage.ToolResult(call.Id, call.Name, "approval denied"));
                    continue;
                }
            }
            if (executed >= maxToolCalls)
            {
                return (executed, null, true);
            }
            progress?.Invoke($"Running tool '{tool.Name}'…", ProgressKind.Tool,
                new Dictionary<string, object?>
                {
                    ["tool"] = tool.Name,
                    ["group"] = tool.Group,
                    ["destructive"] = tool.Destructive,
                    ["requiresApproval"] = tool.RequiresApproval,
                });
            var content = await ExecuteToolAsync(tool, call, resources, cancellationToken).ConfigureAwait(false);
            messages.Add(LLMMessage.ToolResult(call.Id, call.Name, content));
            executed++;
        }
        return (executed, null, false);
    }

    private static async Task<string> ExecuteToolAsync(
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
            return content;
        }
        catch (Exception ex)
        {
            activity?.SetTag("reactifact.tool.succeeded", false);
            activity?.SetStatus(ActivityStatusCode.Error, ex.Message);
            ReactifactTelemetry.RecordToolCall(
                tool.Name, tool.Group, tool.Destructive, tool.RequiresApproval, false,
                watch.Elapsed.TotalMilliseconds, ex.Message,
                arguments: call.ArgumentsJson);
            return "error: " + ex.Message;
        }
    }

    private static async Task<LLMResponse> CompleteAsync(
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

    private static ToolLoopResult Completed(List<LLMMessage> messages, int iterations, int executed) => new()
    {
        Status = ToolLoopStatus.Completed,
        State = new ToolLoopState
        {
            Messages = messages.ToArray(),
            Iterations = iterations,
            ToolCallsExecuted = executed,
        },
    };

    private static ToolLoopResult LimitReached(List<LLMMessage> messages, int iterations, int executed) => new()
    {
        Status = ToolLoopStatus.MaxToolCallsExceeded,
        State = new ToolLoopState
        {
            Messages = messages.ToArray(),
            Iterations = iterations,
            ToolCallsExecuted = executed,
        },
    };

    private static ToolLoopResult Waiting(
        List<LLMMessage> messages,
        LLMToolCall pending,
        IReadOnlyList<LLMToolCall> remaining,
        int iterations,
        int executed) => new()
        {
            Status = ToolLoopStatus.WaitingForApproval,
            State = new ToolLoopState
            {
                Messages = messages.ToArray(),
                PendingCall = pending,
                PendingRemaining = remaining,
                Iterations = iterations,
                ToolCallsExecuted = executed,
            },
        };
}
