namespace Reactifact.AI;

/// <summary>One message in an LLM transcript (text, assistant tool calls or a tool result).</summary>
public sealed record LLMMessage
{
    /// <summary>Message role.</summary>
    public LLMRole Role { get; init; }

    /// <summary>Text content for user/assistant/system/tool messages.</summary>
    public string? Content { get; init; }

    /// <summary>Tool calls requested by an assistant message.</summary>
    public IReadOnlyList<LLMToolCall>? ToolCalls { get; init; }

    /// <summary>Id of the tool call this message answers (for tool results).</summary>
    public string? ToolCallId { get; init; }

    /// <summary>Tool name (for tool results).</summary>
    public string? Name { get; init; }

    /// <summary>Creates a system message.</summary>
    public static LLMMessage System(string content) => new() { Role = LLMRole.System, Content = content };

    /// <summary>Creates a user message.</summary>
    public static LLMMessage User(string content) => new() { Role = LLMRole.User, Content = content };

    /// <summary>Creates an assistant message, optionally with tool calls.</summary>
    public static LLMMessage Assistant(string? content = null, IReadOnlyList<LLMToolCall>? toolCalls = null) =>
        new() { Role = LLMRole.Assistant, Content = content, ToolCalls = toolCalls };

    /// <summary>Creates a tool result message.</summary>
    public static LLMMessage ToolResult(string callId, string name, string content) =>
        new() { Role = LLMRole.Tool, Content = content, ToolCallId = callId, Name = name };
}
