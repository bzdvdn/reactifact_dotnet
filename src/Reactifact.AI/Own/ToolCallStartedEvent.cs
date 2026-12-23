namespace Reactifact.AI;

/// <summary>Emitted before an individual tool call executes.</summary>
/// <param name="Round">1-based round number.</param>
/// <param name="Call">Requested tool call.</param>
/// <param name="Tool">Tool name.</param>
public sealed record ToolCallStartedEvent(int Round, LLMToolCall Call, string Tool) : ToolLoopEvent
{
    /// <inheritdoc />
    public override string Kind => "tool_call";

    /// <inheritdoc />
    public override IReadOnlyDictionary<string, object?> ToPayload() => new Dictionary<string, object?>
    {
        ["round"] = Round,
        ["call_id"] = Call.Id,
        ["tool"] = Tool,
        ["phase"] = "start",
    };
}
