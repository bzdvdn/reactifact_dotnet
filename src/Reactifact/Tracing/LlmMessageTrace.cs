namespace Reactifact;

/// <summary>One prompt message recorded with an LLM call span.</summary>
/// <param name="Role">Message role: system, user, assistant or tool.</param>
/// <param name="Content">Text content of the message, when present.</param>
/// <param name="Name">Tool name for tool result messages, when present.</param>
/// <param name="ToolCallId">Tool call id for tool result messages, when present.</param>
public sealed record LlmMessageTrace(
    string Role,
    string? Content = null,
    string? Name = null,
    string? ToolCallId = null);
