namespace Reactifact.AI;

/// <summary>Emitted after a model round completes.</summary>
/// <param name="Round">1-based round number.</param>
/// <param name="FinishReason">Provider finish reason, when available.</param>
/// <param name="Text">Assistant text returned in this round.</param>
/// <param name="ToolCalls">Names of tool calls requested in this round.</param>
public sealed record RoundEndedEvent(
    int Round,
    string? FinishReason,
    string Text,
    IReadOnlyList<string> ToolCalls) : ToolLoopEvent
{
    /// <inheritdoc />
    public override string Kind => "round_end";

    /// <inheritdoc />
    public override IReadOnlyDictionary<string, object?> ToPayload() => new Dictionary<string, object?>
    {
        ["round"] = Round,
        ["finish_reason"] = FinishReason,
        ["text"] = Text,
        ["tool_calls"] = ToolCalls,
    };
}
