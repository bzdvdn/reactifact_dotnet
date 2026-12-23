namespace Reactifact.AI;

/// <summary>One streamed event from an <see cref="ILLMProvider"/>.</summary>
/// <param name="Text">Text delta, when present.</param>
/// <param name="ToolCall">Tool call delta/final call, when present.</param>
/// <param name="Usage">Usage reported at the end of a stream, when available.</param>
/// <param name="Completed">True on the final event.</param>
public sealed record LLMStreamEvent(
    string? Text = null,
    LLMToolCall? ToolCall = null,
    LLMUsage? Usage = null,
    bool Completed = false);
