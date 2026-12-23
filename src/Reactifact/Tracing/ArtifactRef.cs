namespace Reactifact;

/// <summary>A minimal artifact reference recorded in a trace.</summary>
/// <param name="Id">Artifact id.</param>
/// <param name="Type">Stable type id of the payload.</param>
public sealed record ArtifactRef(string Id, string Type);
