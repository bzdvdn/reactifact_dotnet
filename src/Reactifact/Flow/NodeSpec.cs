namespace Reactifact;

/// <summary>Authoring-time registration record of one node.</summary>
internal sealed class NodeSpec
{
    public required Flow Flow { get; init; }
    public required string Name { get; init; }
    public required Type OutputType { get; init; }
    public required Func<NodeContext, Task<NodeOutput>> Compute { get; init; }
    public required List<KeyValuePair<string, Port>> Bindings { get; init; }
    public string? Provenance { get; init; }
    public int Priority { get; init; }
    public string? Scope { get; init; }
    public FlowStage? Stage { get; init; }

    public PortState PrimaryPortState() => new()
    {
        Flow = Flow,
        ArtifactType = OutputType,
        ValueType = OutputType,
        Event = PortEvent.Created,
        SourceNode = Name,
    };
}
