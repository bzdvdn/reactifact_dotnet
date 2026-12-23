namespace Reactifact.AI;

/// <summary>Emitted for each streamed provider reasoning/thinking delta.</summary>
/// <param name="Round">1-based round number.</param>
/// <param name="Reasoning">Reasoning delta.</param>
public sealed record ReasoningDeltaEvent(int Round, string Reasoning) : ToolLoopEvent
{
    /// <inheritdoc />
    public override string Kind => "reasoning_delta";

    /// <inheritdoc />
    public override IReadOnlyDictionary<string, object?> ToPayload() => new Dictionary<string, object?>
    {
        ["round"] = Round,
        ["reasoning"] = Reasoning,
    };
}
