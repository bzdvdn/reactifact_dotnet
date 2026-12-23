namespace Reactifact;

/// <summary>A reference to an artifact recorded in a trace.</summary>
/// <param name="Id">Artifact id.</param>
/// <param name="Type">Stable type id of the payload.</param>
public sealed record ArtifactRef(string Id, string Type)
{
    /// <summary>Artifact version at the time of the span, when known.</summary>
    public int Version { get; init; }

    /// <summary>Operation observed by the span: read, create, update or delete.</summary>
    public string OpType { get; init; } = "";

    /// <summary>Truncated JSON preview of the artifact payload, when captured.</summary>
    public string? Data { get; init; }
}
