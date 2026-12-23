namespace Reactifact.AI;

/// <summary>Emitted for each streamed assistant text delta.</summary>
/// <param name="Round">1-based round number.</param>
/// <param name="Text">Text delta.</param>
public sealed record TextDeltaEvent(int Round, string Text) : ToolLoopEvent
{
    /// <inheritdoc />
    public override string Kind => "llm_delta";

    /// <inheritdoc />
    public override IReadOnlyDictionary<string, object?> ToPayload() => new Dictionary<string, object?>
    {
        ["round"] = Round,
        ["text"] = Text,
    };
}
