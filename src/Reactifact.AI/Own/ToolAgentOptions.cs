namespace Reactifact.AI;

/// <summary>Configuration for <see cref="ToolAgentFlowExtensions.AddToolAgent{TSource}"/>.</summary>
public sealed class ToolAgentOptions
{
    /// <summary>Provider used for model calls; resolved from <see cref="RuntimeResources"/> when null.</summary>
    public ILLMProvider? Provider { get; init; }

    /// <summary>Optional system prompt sent with every model call.</summary>
    public string? SystemPrompt { get; init; }

    /// <summary>Optional model id sent with every model call.</summary>
    public string? Model { get; init; }

    /// <summary>Optional sampling temperature.</summary>
    public double? Temperature { get; init; }

    /// <summary>Optional maximum output tokens.</summary>
    public int? MaxOutputTokens { get; init; }

    /// <summary>Maximum number of model calls in the loop (default 8).</summary>
    public int MaxIterations { get; init; } = 8;

    /// <summary>Maximum number of tool executions in the loop (default 16).</summary>
    public int MaxToolCalls { get; init; } = 16;

    /// <summary>
    /// When true (default), approval-required or destructive tools pause the
    /// flow with a <see cref="PendingQuestion"/> and resume after a human
    /// answers <see cref="ToolApprovalAnswer"/>.
    /// </summary>
    public bool Hitl { get; init; } = true;

    /// <summary>
    /// Optional approval gate consulted before pausing. Returning
    /// <see cref="ToolApprovalOutcome.Pending"/> (or leaving the gate null)
    /// pauses for a human; returning Approved/Denied resolves the call
    /// immediately. Ignored when <see cref="Hitl"/> is false and no gate is set
    /// (approval-required calls are denied automatically).
    /// </summary>
    public IToolApprovalGate? ApprovalGate { get; init; }

    /// <summary>Optional custom question text for a pending tool call.</summary>
    public Func<LLMTool, LLMToolCall, string>? QuestionText { get; init; }

    /// <summary>Priority passed to the flow node registration.</summary>
    public int Priority { get; init; }

    /// <summary>Use the provider streaming API and emit typed text/reasoning/tool deltas.</summary>
    public bool Stream { get; init; }

    /// <summary>How a final answer is produced after reaching a budget or round limit.</summary>
    public ToolLoopFinalAnswerMode FinalAnswerOnBudget { get; init; } = ToolLoopFinalAnswerMode.Always;

    /// <summary>Optional truncation limit for model-facing tool output.</summary>
    public int? MaxObservationChars { get; init; }

    /// <summary>Optional number of newest tool observations kept inline.</summary>
    public int? KeepRecentObservations { get; init; }

    /// <summary>Optional declarative tool policy evaluated before approval gates and execution.</summary>
    public IToolPolicy? ToolPolicy { get; init; }

    /// <summary>Optional typed loop event callback.</summary>
    public Action<ToolLoopEvent>? OnEvent { get; init; }

    /// <summary>Maximum clarifying questions one agent run may ask (default 2).</summary>
    public int MaxAsks { get; init; } = 2;

    /// <summary>Optional status-announcement formatter used when a clarification is answered.</summary>
    public Func<string, string>? ResumeAnnounce { get; init; }

    /// <summary>Optional token/cost/time budget forwarded to the tool loop.</summary>
    public Budget? Budget { get; init; }

    /// <summary>Optional pricer forwarded to the tool loop (falls back to runtime resources).</summary>
    public Pricer? Pricer { get; init; }

    /// <summary>Optional quota key forwarded to the tool loop.</summary>
    public string? QuotaKey { get; init; }

    /// <summary>Optional progress message emitted before each model call.</summary>
    public string? ThinkingMessage { get; init; }

    /// <summary>Optional progress template emitted while a tool executes.</summary>
    public string? RunningToolMessage { get; init; }

    /// <summary>Optional progress template emitted when a paused tool call resumes.</summary>
    public string? ResumingToolMessage { get; init; }

    /// <summary>Optional progress template emitted while waiting for tool approval.</summary>
    public string? WaitingForApprovalMessage { get; init; }
}
