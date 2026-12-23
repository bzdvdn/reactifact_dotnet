namespace Reactifact.AI;

/// <summary>Emitted after a tool call finishes or is blocked.</summary>
/// <param name="Round">1-based round number.</param>
/// <param name="CallId">Provider call id.</param>
/// <param name="Tool">Tool name.</param>
/// <param name="Ok">True when the tool completed without error.</param>
/// <param name="Chars">Model-facing output length in characters.</param>
/// <param name="Error">Error message, when the call failed or was blocked.</param>
public sealed record ToolResultReadyEvent(
    int Round,
    string CallId,
    string Tool,
    bool Ok,
    int Chars,
    string? Error) : ToolLoopEvent
{
    /// <inheritdoc />
    public override string Kind => "tool_result";

    /// <inheritdoc />
    public override IReadOnlyDictionary<string, object?> ToPayload() => new Dictionary<string, object?>
    {
        ["round"] = Round,
        ["call_id"] = CallId,
        ["tool"] = Tool,
        ["phase"] = "end",
        ["ok"] = Ok,
        ["error"] = Error is not null,
        ["chars"] = Chars,
        ["message"] = Ok ? $"Tool '{Tool}' returned {Chars} chars" : $"Tool '{Tool}' failed",
    };
}
