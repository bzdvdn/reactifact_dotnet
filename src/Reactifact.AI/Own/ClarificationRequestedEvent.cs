namespace Reactifact.AI;

/// <summary>Emitted when a HITL tool loop asks the human a clarifying question.</summary>
/// <param name="Round">1-based model round that produced the question.</param>
/// <param name="Question">Question text shown to the human.</param>
public sealed record ClarificationRequestedEvent(int Round, string Question) : ToolLoopEvent
{
    /// <inheritdoc />
    public override string Kind => "clarification_requested";

    /// <inheritdoc />
    public override IReadOnlyDictionary<string, object?> ToPayload() => new Dictionary<string, object?>
    {
        ["round"] = Round,
        ["question"] = Question,
    };
}
