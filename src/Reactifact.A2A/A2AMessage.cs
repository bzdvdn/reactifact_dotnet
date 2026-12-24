namespace Reactifact.A2A;
/// <summary>A communication turn: role plus one or more parts.</summary>
public sealed record A2AMessage
{
    /// <summary>Wire discriminator (<c>message</c>).</summary>
    public string Kind { get; init; } = "message";
    /// <summary>Message id.</summary>
    public string MessageId { get; init; } = "";
    /// <summary>Role: user or agent.</summary>
    public string Role { get; init; } = "user";
    /// <summary>Message parts.</summary>
    public IReadOnlyList<A2APart> Parts { get; init; } = [];
    /// <summary>Conversation/context id.</summary>
    public string? ContextId { get; init; }
    /// <summary>Owning task id.</summary>
    public string? TaskId { get; init; }
    /// <summary>Optional metadata.</summary>
    public IReadOnlyDictionary<string, object?> Metadata { get; init; } = new Dictionary<string, object?>();
    /// <summary>Referenced task ids.</summary>
    public IReadOnlyList<string> ReferenceTaskIds { get; init; } = [];
    /// <summary>Concatenated text of all parts.</summary>
    public string Text => string.Join("\n", Parts.Select(part => part.AsText()).Where(text => text.Length > 0));
    /// <summary>Creates a user message.</summary>
    public static A2AMessage User(string text, string? taskId = null, string? contextId = null) =>
        new() { MessageId = Guid.NewGuid().ToString("N"), Role = "user", Parts = [A2APart.TextPart(text)], TaskId = taskId, ContextId = contextId };
    /// <summary>Creates an agent message.</summary>
    public static A2AMessage Agent(string text, string? taskId = null, string? contextId = null) =>
        new() { MessageId = Guid.NewGuid().ToString("N"), Role = "agent", Parts = [A2APart.TextPart(text)], TaskId = taskId, ContextId = contextId };
}
