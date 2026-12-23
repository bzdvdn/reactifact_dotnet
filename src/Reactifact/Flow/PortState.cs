namespace Reactifact;

/// <summary>Immutable internal state shared by all typed ports.</summary>
internal sealed record PortState
{
    public required Flow Flow { get; init; }
    public required Type ArtifactType { get; init; }
    public Type ValueType { get; init; } = typeof(object);
    public PortEvent Event { get; init; } = PortEvent.Created;
    public bool IsTrigger { get; init; } = true;
    public bool IsOptional { get; init; }
    public bool IsMany { get; init; }
    public bool IsDebounced { get; init; }
    public bool IncludeSubclasses { get; init; }
    public bool IsInput { get; init; }
    public Func<object, bool>? Predicate { get; init; }
    public string? SourceNode { get; init; }
    public string? Name { get; init; }
    public IReadOnlyList<Port>? AnyOfPorts { get; init; }
    public JoinGroup? Join { get; init; }
    public JoinMember? JoinMember { get; init; }
    public bool IsUnscoped { get; init; }
}
