namespace Reactifact.AI;

/// <summary>Emitted when a tool-loop round starts.</summary>
/// <param name="Round">1-based round number.</param>
public sealed record RoundStartedEvent(int Round) : ToolLoopEvent
{
    /// <inheritdoc />
    public override string Kind => "round_start";

    /// <inheritdoc />
    public override IReadOnlyDictionary<string, object?> ToPayload() =>
        new Dictionary<string, object?> { ["round"] = Round };
}
