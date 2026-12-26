using System.Text.Json;

namespace Reactifact;

/// <summary>
/// Applies a sequence of <see cref="SessionDelta"/> entries to a base snapshot.
/// Indexes artifacts, deletions, versions and commits so merging is O(base + deltas)
/// instead of scanning accumulated lists per delta entry.
/// </summary>
internal static class SessionDeltaMerger
{
    public static ContextSnapshot Merge(string baseJson, IReadOnlyList<SessionDelta> deltas)
    {
        var baseSnapshot = JsonSerializer.Deserialize<ContextSnapshot>(baseJson, JsonDefaults.Options)
                           ?? throw new InvalidOperationException("stored session snapshot JSON is null");
        return MergeSnapshot(baseSnapshot, deltas);
    }

    public static ContextSnapshot MergeSnapshot(ContextSnapshot baseSnapshot, IReadOnlyList<SessionDelta> deltas)
    {
        ArgumentNullException.ThrowIfNull(baseSnapshot);
        ArgumentNullException.ThrowIfNull(deltas);

        var artifacts = baseSnapshot.Artifacts.ToList();
        var deleted = baseSnapshot.Deleted.ToList();
        var versions = baseSnapshot.Versions.ToList();
        var commits = baseSnapshot.Commits.ToList();
        var relations = baseSnapshot.Relations;
        var events = baseSnapshot.Events;
        var version = baseSnapshot.Version;

        var artifactIndex = new Dictionary<string, int>(artifacts.Count, StringComparer.Ordinal);
        for (var i = 0; i < artifacts.Count; i++)
        {
            artifactIndex[artifacts[i].Id] = i;
        }
        var deletedIndex = new Dictionary<string, int>(deleted.Count, StringComparer.Ordinal);
        for (var i = 0; i < deleted.Count; i++)
        {
            deletedIndex[deleted[i].Id] = i;
        }
        var versionIndex = new Dictionary<(string ArtifactId, int Version), int>(versions.Count);
        for (var i = 0; i < versions.Count; i++)
        {
            versionIndex[(versions[i].ArtifactId, versions[i].Version)] = i;
        }
        var commitIndex = new HashSet<string>(commits.Count, StringComparer.Ordinal);
        foreach (var commit in commits)
        {
            commitIndex.Add(commit.Id);
        }

        foreach (var delta in deltas)
        {
            foreach (var artifact in delta.Artifacts)
            {
                if (artifactIndex.TryGetValue(artifact.Id, out var index))
                {
                    artifacts[index] = artifact;
                }
                else
                {
                    artifactIndex[artifact.Id] = artifacts.Count;
                    artifacts.Add(artifact);
                }
            }
            foreach (var artifact in delta.Deleted)
            {
                if (deletedIndex.TryGetValue(artifact.Id, out var index))
                {
                    deleted[index] = artifact;
                }
                else
                {
                    deletedIndex[artifact.Id] = deleted.Count;
                    deleted.Add(artifact);
                }
            }
            foreach (var record in delta.Versions)
            {
                var key = (record.ArtifactId, record.Version);
                if (versionIndex.TryGetValue(key, out var index))
                {
                    versions[index] = record;
                }
                else
                {
                    versionIndex[key] = versions.Count;
                    versions.Add(record);
                }
            }
            foreach (var commit in delta.Commits)
            {
                if (commitIndex.Add(commit.Id))
                {
                    commits.Add(commit);
                }
            }
            relations = delta.Relations;
            events = delta.Events;
            version = delta.Version;
        }

        return new ContextSnapshot
        {
            Version = version,
            BaseVersion = baseSnapshot.BaseVersion,
            Artifacts = artifacts,
            Deleted = deleted,
            Versions = versions,
            Relations = relations,
            Events = events,
            Commits = commits,
        };
    }
}
