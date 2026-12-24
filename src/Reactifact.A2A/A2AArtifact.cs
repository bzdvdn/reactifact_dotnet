namespace Reactifact.A2A;
/// <summary>A concrete deliverable produced by an agent during a task.</summary>
public sealed record A2AArtifact
{
    /// <summary>Artifact id.</summary>
    public string ArtifactId { get; init; } = "";
    /// <summary>Human-readable name.</summary>
    public string Name { get; init; } = "";
    /// <summary>Description.</summary>
    public string Description { get; init; } = "";
    /// <summary>Artifact parts.</summary>
    public IReadOnlyList<A2APart> Parts { get; init; } = [];
    /// <summary>Optional metadata.</summary>
    public IReadOnlyDictionary<string, object?> Metadata { get; init; } = new Dictionary<string, object?>();
}
