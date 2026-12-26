namespace Reactifact;

/// <summary>
/// Complete persisted form of a <see cref="Context"/>: active and deleted
/// artifacts, version history, provenance, pending events and commits.
/// </summary>
public sealed record ContextSnapshot
{
    /// <summary>Context state version (total number of commits ever applied).</summary>
    public int Version { get; init; }

    /// <summary>Oldest commit version retained in <see cref="Commits"/> after history compaction (0 when full history is present).</summary>
    public int BaseVersion { get; init; }

    /// <summary>Active artifacts in insertion order.</summary>
    public IReadOnlyList<ArtifactSnapshot> Artifacts { get; init; } = [];

    /// <summary>Last snapshots of deleted artifacts.</summary>
    public IReadOnlyList<ArtifactSnapshot> Deleted { get; init; } = [];

    /// <summary>Version history of every known artifact.</summary>
    public IReadOnlyList<ArtifactVersionSnapshot> Versions { get; init; } = [];

    /// <summary>Provenance edges in insertion order.</summary>
    public IReadOnlyList<Relation> Relations { get; init; } = [];

    /// <summary>Pending events in FIFO order.</summary>
    public IReadOnlyList<EventSnapshot> Events { get; init; } = [];

    /// <summary>Commit log in order.</summary>
    public IReadOnlyList<Commit> Commits { get; init; } = [];
}
