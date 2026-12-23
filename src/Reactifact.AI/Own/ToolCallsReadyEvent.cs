namespace Reactifact.AI;

/// <summary>Emitted once per round before the requested tool calls execute.</summary>
/// <param name="Round">1-based round number.</param>
/// <param name="Calls">Tool calls requested by the model.</param>
public sealed record ToolCallsReadyEvent(int Round, IReadOnlyList<LLMToolCall> Calls) : ToolLoopEvent
{
    /// <inheritdoc />
    public override string Kind => "tool_calls";

    /// <inheritdoc />
    public override IReadOnlyDictionary<string, object?> ToPayload() => new Dictionary<string, object?>
    {
        ["round"] = Round,
        ["calls"] = Calls,
    };
}
