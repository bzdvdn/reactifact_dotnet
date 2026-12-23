namespace Reactifact.AI;

/// <summary>Emitted for a streamed tool-call delta or assembled tool call.</summary>
/// <param name="Round">1-based round number.</param>
/// <param name="Index">Zero-based tool call slot index.</param>
/// <param name="CallId">Provider call id, when known.</param>
/// <param name="Call">Assembled call for non-streaming providers, when available.</param>
/// <param name="ArgumentsDelta">Raw argument fragment, when available.</param>
public sealed record ToolCallDeltaEvent(
    int Round,
    int Index,
    string? CallId,
    LLMToolCall? Call = null,
    string? ArgumentsDelta = null) : ToolLoopEvent
{
    /// <inheritdoc />
    public override string Kind => "tool_call_delta";

    /// <inheritdoc />
    public override IReadOnlyDictionary<string, object?> ToPayload() => new Dictionary<string, object?>
    {
        ["round"] = Round,
        ["index"] = Index,
        ["call_id"] = CallId ?? "",
        ["delta"] = new Dictionary<string, object?>
        {
            ["index"] = Index,
            ["id"] = CallId,
            ["name"] = Call?.Name,
            ["arguments"] = Call?.ArgumentsJson ?? ArgumentsDelta,
        },
    };
}
