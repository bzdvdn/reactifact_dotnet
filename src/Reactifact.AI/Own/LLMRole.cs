namespace Reactifact.AI;

/// <summary>Role of an <see cref="LLMMessage"/> in a chat transcript.</summary>
public enum LLMRole
{
    /// <summary>System instruction.</summary>
    System,

    /// <summary>User message.</summary>
    User,

    /// <summary>Assistant (model) message, optionally carrying tool calls.</summary>
    Assistant,

    /// <summary>Tool result message.</summary>
    Tool,
}
