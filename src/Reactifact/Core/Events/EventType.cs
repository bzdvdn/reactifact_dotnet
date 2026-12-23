namespace Reactifact;

/// <summary>The kind of state change an <see cref="ArtifactEvent"/> describes.</summary>
public enum EventType
{
    /// <summary>The first version of an artifact was created.</summary>
    ArtifactCreated,

    /// <summary>An artifact received a new version.</summary>
    ArtifactUpdated,

    /// <summary>An active artifact was removed from the context.</summary>
    ArtifactDeleted,

    /// <summary>An artifact was read by a commit that is now stale.</summary>
    ArtifactStale,
}
