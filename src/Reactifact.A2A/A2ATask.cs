namespace Reactifact.A2A;
/// <summary>A stateful unit of work: the A2A analogue of one run.</summary>
public sealed record A2ATask
{
    /// <summary>Wire discriminator (<c>task</c>).</summary>
    public string Kind { get; init; } = "task";
    /// <summary>Task id.</summary>
    public string Id { get; init; } = "";
    /// <summary>Conversation/context id.</summary>
    public string ContextId { get; init; } = "";
    /// <summary>Task status.</summary>
    public A2ATaskStatus Status { get; init; } = new();
    /// <summary>Produced artifacts.</summary>
    public IReadOnlyList<A2AArtifact> Artifacts { get; init; } = [];
    /// <summary>Conversation history.</summary>
    public IReadOnlyList<A2AMessage> History { get; init; } = [];
    /// <summary>Optional metadata.</summary>
    public IReadOnlyDictionary<string, object?> Metadata { get; init; } = new Dictionary<string, object?>();
}
