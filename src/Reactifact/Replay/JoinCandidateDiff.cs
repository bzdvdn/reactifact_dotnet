namespace Reactifact;

/// <summary>A recorded join candidate whose current artifact changed.</summary>
public sealed record JoinCandidateDiff
{
    /// <summary>Artifact id.</summary>
    public string ArtifactId { get; init; } = "";

    /// <summary>Version recorded in the ambiguous join error.</summary>
    public int RecordedVersion { get; init; }

    /// <summary>Content hash recorded in the ambiguous join error.</summary>
    public string RecordedHash { get; init; } = "";

    /// <summary>Current artifact version.</summary>
    public int CurrentVersion { get; init; }

    /// <summary>Current artifact content hash.</summary>
    public string CurrentHash { get; init; } = "";
}
