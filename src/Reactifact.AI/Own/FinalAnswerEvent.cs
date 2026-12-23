namespace Reactifact.AI;

/// <summary>Emitted once when a tool loop reaches its final answer or stop state.</summary>
/// <param name="Text">Final answer text.</param>
/// <param name="Status">Loop stop status.</param>
/// <param name="StopReason">Normalized stop reason: completed, max_rounds, budget or fallback.</param>
/// <param name="BudgetSource">Budget limit that stopped the loop, when any.</param>
/// <param name="Fallback">True when a fallback answer path was used.</param>
/// <param name="Budget">True when the stop was caused by a budget limit.</param>
public sealed record FinalAnswerEvent(
    string Text,
    ToolLoopStatus Status,
    string StopReason = "completed",
    ToolLoopBudgetSource? BudgetSource = null,
    bool Fallback = false,
    bool Budget = false) : ToolLoopEvent
{
    /// <inheritdoc />
    public override string Kind => "final";

    /// <inheritdoc />
    public override IReadOnlyDictionary<string, object?> ToPayload() => new Dictionary<string, object?>
    {
        ["text"] = Text,
        ["stop_reason"] = StopReason,
        ["budget_source"] = BudgetSource,
        ["fallback"] = Fallback,
        ["budget"] = Budget,
    };
}
