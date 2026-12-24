namespace Reactifact.AI;

/// <summary>Final typed result produced by the HITL-capable tool-agent flow recipe.</summary>
/// <param name="Status">How the underlying <see cref="ToolLoop"/> stopped.</param>
/// <param name="Text">Final assistant text, or empty when no assistant text was produced.</param>
/// <param name="Messages">Full transcript accumulated by the loop.</param>
/// <param name="Iterations">Number of model calls performed.</param>
/// <param name="ToolCallsExecuted">Number of tool executions performed.</param>
public sealed record ToolAgentReply(
    ToolLoopStatus Status,
    string Text,
    IReadOnlyList<LLMMessage> Messages,
    int Iterations,
    int ToolCallsExecuted)
{
    /// <summary>Full tool observations collected by the underlying loop.</summary>
    public IReadOnlyList<ToolObservation> Observations { get; init; } = [];

    /// <summary>Normalized stop reason of the underlying loop.</summary>
    public string StopReason { get; init; } = "completed";

    /// <summary>Budget limit that stopped the loop, when any.</summary>
    public ToolLoopBudgetSource? BudgetSource { get; init; }

    /// <summary>Prompt tokens consumed by the underlying loop.</summary>
    public long PromptTokens { get; init; }

    /// <summary>Completion tokens consumed by the underlying loop.</summary>
    public long CompletionTokens { get; init; }

    /// <summary>Total tokens consumed by the underlying loop.</summary>
    public long TotalTokens => PromptTokens + CompletionTokens;

    /// <summary>Cost accounted by the underlying loop.</summary>
    public double Cost { get; init; }
}
