namespace Reactifact;

/// <summary>One artifact that participated in an ambiguous join.</summary>
public sealed record JoinCandidate
{
    /// <summary>Artifact id.</summary>
    public string ArtifactId { get; init; } = "";

    /// <summary>Artifact payload type name.</summary>
    public string ArtifactType { get; init; } = "";

    /// <summary>Artifact version at the time of the error.</summary>
    public int Version { get; init; }

    /// <summary>Canonical content hash of the candidate payload.</summary>
    public string ContentHash { get; init; } = "";
}
