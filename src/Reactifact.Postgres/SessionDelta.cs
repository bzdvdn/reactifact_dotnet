namespace Reactifact.Postgres;

/// <summary>Incremental session-log entry appended between snapshot compactions.</summary>
internal sealed record SessionDelta
{
    public int Version { get; init; }
    public IReadOnlyList<ArtifactSnapshot> Artifacts { get; init; } = [];
    public IReadOnlyList<ArtifactSnapshot> Deleted { get; init; } = [];
    public IReadOnlyList<ArtifactVersionSnapshot> Versions { get; init; } = [];
    public IReadOnlyList<Relation> Relations { get; init; } = [];
    public IReadOnlyList<EventSnapshot> Events { get; init; } = [];
    public IReadOnlyList<Commit> Commits { get; init; } = [];

    public static SessionDelta FromSnapshots(ContextSnapshot previous, ContextSnapshot current)
    {
        var artifactKeys = previous.Artifacts.ToDictionary(
            artifact => artifact.Id,
            artifact => (artifact.Version, artifact.ContentHash), StringComparer.Ordinal);
        var artifacts = current.Artifacts.Where(artifact =>
            !artifactKeys.TryGetValue(artifact.Id, out var old) ||
            old.Version != artifact.Version ||
            !string.Equals(old.ContentHash, artifact.ContentHash, StringComparison.Ordinal)).ToArray();
        var deletedKeys = previous.Deleted.ToDictionary(
            artifact => artifact.Id,
            artifact => (artifact.Version, artifact.ContentHash), StringComparer.Ordinal);
        var deleted = current.Deleted.Where(artifact =>
            !deletedKeys.TryGetValue(artifact.Id, out var old) ||
            old.Version != artifact.Version ||
            !string.Equals(old.ContentHash, artifact.ContentHash, StringComparison.Ordinal)).ToArray();
        var versionKeys = previous.Versions
            .Select(record => (record.ArtifactId, record.Version))
            .ToHashSet();
        var versions = current.Versions
            .Where(record => !versionKeys.Contains((record.ArtifactId, record.Version)))
            .ToArray();
        var commitIds = previous.Commits.Select(commit => commit.Id).ToHashSet(StringComparer.Ordinal);
        var commits = current.Commits.Where(commit => !commitIds.Contains(commit.Id)).ToArray();
        return new SessionDelta
        {
            Version = current.Version,
            Artifacts = artifacts,
            Deleted = deleted,
            Versions = versions,
            Relations = current.Relations,
            Events = current.Events,
            Commits = commits,
        };
    }
}
