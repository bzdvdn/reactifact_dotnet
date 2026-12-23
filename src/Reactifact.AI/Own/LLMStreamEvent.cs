namespace Reactifact.AI;

/// <summary>One streamed event from an <see cref="ILLMProvider"/>.</summary>
/// <param name="Text">Text delta, when present.</param>
/// <param name="ToolCall">Tool call delta/final call, when present.</param>
/// <param name="Usage">Usage reported at the end of a stream, when available.</param>
/// <param name="Completed">True on the final event.</param>
/// <param name="Reasoning">Reasoning/thinking delta, when present.</param>
/// <param name="ToolCallIndex">Slot index for a streamed tool-call event, when known.</param>
/// <param name="ArgumentsDelta">Raw argument fragment for a streamed tool call, when known.</param>
/// <param name="Model">Model id reported on a terminal event, when known.</param>
/// <param name="FinishReason">Provider finish reason on a terminal event, when known.</param>
public sealed record LLMStreamEvent(
    string? Text = null,
    LLMToolCall? ToolCall = null,
    LLMUsage? Usage = null,
    bool Completed = false,
    string? Reasoning = null,
    int? ToolCallIndex = null,
    string? ArgumentsDelta = null,
    string? Model = null,
    string? FinishReason = null);
