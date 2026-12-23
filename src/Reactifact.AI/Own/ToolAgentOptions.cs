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
}
