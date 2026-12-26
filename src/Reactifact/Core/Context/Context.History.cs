using System.Reflection;

namespace Reactifact;

public sealed partial class Context
{
    // ------------------------------------------------------------- history

    /// <inheritdoc />
    public IReadOnlyList<Commit> Commits => _commits.ToArray();

    /// <inheritdoc />
    public IReadOnlyList<Commit> History() => Commits;

    /// <summary>Returns the commit history as lightweight checkpoints (oldest to head).</summary>
    public IReadOnlyList<ContextCheckpoint> Checkpoints() =>
        _commits.Select(ToCheckpoint).ToArray();

    /// <summary>Resolves a checkpoint by commit id or context version, or null when not found.</summary>
    public ContextCheckpoint? Checkpoint(string commitId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(commitId);
        var commit = _commits.LastOrDefault(item => item.Id == commitId);
        return commit is null ? null : ToCheckpoint(commit);
    }

    /// <summary>Resolves a checkpoint by context version, or null when not found.</summary>
    public ContextCheckpoint? Checkpoint(int version)
    {
        var commit = _commits.LastOrDefault(item => item.Version == version);
        return commit is null ? null : ToCheckpoint(commit);
    }

    /// <summary>Reconstructs committed state at a commit checkpoint.</summary>
    public Context At(ContextCheckpoint checkpoint)
    {
        ArgumentNullException.ThrowIfNull(checkpoint);
        return At(checkpoint.Version);
    }

    /// <summary>Reconstructs committed state at a commit id.</summary>
    public Context At(string commitId)
    {
        var checkpoint = Checkpoint(commitId)
                         ?? throw new KeyNotFoundException($"checkpoint '{commitId}' not found");
        return At(checkpoint.Version);
    }

    private static ContextCheckpoint ToCheckpoint(Commit commit) =>
        new(commit.Id, commit.Version, commit.ParentId, commit.Timestamp, commit.Author, commit.Writes);

    /// <inheritdoc />
    public IReadOnlyList<ArtifactVersion> VersionHistory(string artifactId) =>
        _versions.TryGetValue(artifactId, out var list) ? list.ToArray() : [];

    /// <inheritdoc />
    public ArtifactVersion? ArtifactVersion(string artifactId, int version) =>
        _versions.TryGetValue(artifactId, out var list) ? list.LastOrDefault(v => v.Version == version) : null;

    internal IReadOnlyDictionary<string, List<ArtifactVersion>> VersionsById => _versions;

    internal IReadOnlyDictionary<string, IArtifact> DeletedSnapshots => _deletedSnapshots;

    internal static Context Restore(
        TimeProvider timeProvider,
        int version,
        IReadOnlyList<IArtifact> artifacts,
        IReadOnlyDictionary<string, List<ArtifactVersion>> versions,
        IReadOnlyDictionary<string, IArtifact> deletedSnapshots,
        IReadOnlyList<Relation> relations,
        IReadOnlyList<ArtifactEvent> events,
        IReadOnlyList<Commit> commits,
        RuntimeResources? resources = null,
        int baseVersion = 0)
    {
        var context = new Context(timeProvider, resources)
        {
            _versions = versions.ToDictionary(
                pair => pair.Key,
                pair => new List<ArtifactVersion>(pair.Value),
                StringComparer.Ordinal),
            _deletedSnapshots = new Dictionary<string, IArtifact>(deletedSnapshots, StringComparer.Ordinal),
            _relations = [.. relations],
            _events = [.. events],
            _commits = [.. commits],
            _version = version,
            _baseVersion = baseVersion,
        };
        context._artifacts = new Dictionary<string, IArtifact>(StringComparer.Ordinal);
        foreach (var artifact in artifacts)
        {
            context._artifacts[artifact.Id] = artifact;
            context.AppendOrder(artifact.Id);
        }
        foreach (var relation in relations)
        {
            context._relationSet.Add(relation);
        }
        foreach (var commit in commits)
        {
            context._staleDependents.Add(commit);
        }
        return context;
    }

    /// <summary>
    /// Reconstructs the committed state at the given commit version (0 is the
    /// seed state before the first commit). Pending events are empty, and
    /// provenance edges added outside patches are not versioned.
    /// </summary>
    public Context At(int version)
    {
        if (version < _baseVersion || version > _version)
        {
            throw new ArgumentOutOfRangeException(nameof(version), version,
                $"version must be between {_baseVersion} and {_version}");
        }
        if (version == _version)
        {
            var copy = Clone();
            copy._events.Clear();
            return copy;
        }
        if (_baseVersion > 0)
        {
            throw new InvalidOperationException(
                $"history before compaction boundary {_baseVersion} is no longer available; " +
                $"only the current version {_version} can be reconstructed");
        }

        var commitVersion = _commits.ToDictionary(c => c.Id, c => c.Version, StringComparer.Ordinal);
        var selected = _commits.Where(c => c.Version <= version).OrderBy(c => c.Version).ToArray();
        var working = new Dictionary<string, IArtifact>(StringComparer.Ordinal);
        var order = new List<string>();
        var deleted = new Dictionary<string, IArtifact>(StringComparer.Ordinal);
        var histories = new Dictionary<string, List<ArtifactVersion>>(StringComparer.Ordinal);
        var versionLookup = new Dictionary<(string CommitId, string ArtifactId), ArtifactVersion>();
        foreach (var pair in _versions)
        {
            foreach (var record in pair.Value)
            {
                if (record.CommitId is { } commitId &&
                    commitVersion.TryGetValue(commitId, out var commitNumber) &&
                    commitNumber <= version)
                {
                    versionLookup[(commitId, record.ArtifactId)] = record;
                }
            }
            var seed = pair.Value.LastOrDefault(record => record.CommitId is null);
            if (seed is not null)
            {
                histories[pair.Key] = [seed];
                working[pair.Key] = ArtifactFromVersion(seed, null);
                order.Add(pair.Key);
            }
        }

        var relations = new List<Relation>();
        foreach (var commit in selected)
        {
            foreach (var operation in commit.Operations)
            {
                switch (operation.Kind)
                {
                    case "create" or "refresh" or "update":
                        if (!versionLookup.TryGetValue((commit.Id, operation.ArtifactId), out var record))
                        {
                            break;
                        }
                        var artifact = ArtifactFromVersion(record, commit.Author);
                        if (!working.ContainsKey(operation.ArtifactId))
                        {
                            order.Add(operation.ArtifactId);
                        }
                        working[operation.ArtifactId] = artifact;
                        deleted.Remove(operation.ArtifactId);
                        AddHistory(histories, record);
                        break;
                    case "delete":
                        if (working.Remove(operation.ArtifactId, out var snapshot))
                        {
                            order.Remove(operation.ArtifactId);
                            deleted[operation.ArtifactId] = snapshot;
                        }
                        break;
                    case "link":
                        var edge = new Relation(operation.ArtifactId, operation.Relation ?? "",
                            operation.TargetId ?? "");
                        if (!relations.Contains(edge))
                        {
                            relations.Add(edge);
                        }
                        break;
                    case "unlink":
                        relations.RemoveAll(r =>
                            r.SourceId == operation.ArtifactId &&
                            (operation.Relation is null || r.RelationName == operation.Relation) &&
                            (operation.TargetId is null || r.TargetId == operation.TargetId));
                        break;
                }
            }
        }
        return Restore(_time, version, order.Select(id => working[id]).ToArray(), histories, deleted,
            relations, [], selected);
    }

    private static void AddHistory(Dictionary<string, List<ArtifactVersion>> histories, ArtifactVersion record)
    {
        if (!histories.TryGetValue(record.ArtifactId, out var list))
        {
            list = [];
            histories[record.ArtifactId] = list;
        }
        if (!list.Any(existing => existing.Version == record.Version))
        {
            list.Add(record);
        }
    }

    private static IArtifact ArtifactFromVersion(ArtifactVersion record, string? producedBy) =>
        ArtifactFactory.Create(
            record.DataType,
            record.ArtifactId,
            record.Data,
            record.Version,
            record.ContentHash,
            record.CreatedAt ?? default,
            producedBy);

    /// <summary>Creates an isolated branch of the context; artifacts are immutable and shared safely.</summary>
    public Context Branch() => Clone();

    /// <summary>
    /// Merges active artifacts and provenance edges of another context into a
    /// copy of this one. Same-id artifacts with different content are conflicts
    /// resolved by <paramref name="policy"/>; the merge itself is recorded as a
    /// single commit when it changes state.
    /// </summary>
    /// <exception cref="MergeConflictException">Conflicts exist and the policy is <see cref="MergePolicy.FailOnConflict"/>.</exception>
    public Context Merge(Context other, MergePolicy policy = MergePolicy.FailOnConflict) =>
        Merge(other, resolvers: null, policy);

    /// <summary>
    /// Merges another context, resolving same-id conflicts with per-payload-type
    /// resolvers (<c>(mine, theirs) =&gt; resolved</c>). Conflicts without a
    /// resolver fall back to <paramref name="policy"/>.
    /// </summary>
    /// <exception cref="MergeConflictException">An unresolved conflict exists and the policy is <see cref="MergePolicy.FailOnConflict"/>.</exception>
    public Context Merge(
        Context other,
        IReadOnlyDictionary<Type, Func<object, object, object>>? resolvers,
        MergePolicy policy = MergePolicy.FailOnConflict)
    {
        ArgumentNullException.ThrowIfNull(other);
        var conflicts = new List<MergeConflict>();
        foreach (var artifact in other.ListAll())
        {
            var current = Get(artifact.Id);
            if (current is not null &&
                (current.DataType != artifact.DataType || current.ContentHash != artifact.ContentHash))
            {
                conflicts.Add(new MergeConflict(artifact.Id, current.ContentHash, artifact.ContentHash));
            }
        }
        if (resolvers is null && conflicts.Count > 0 && policy == MergePolicy.FailOnConflict)
        {
            throw new MergeConflictException(conflicts);
        }

        var merged = Clone();
        var patch = new Patch { Author = "merge" };
        foreach (var artifact in other.ListAll())
        {
            var current = merged.Get(artifact.Id);
            if (current is null)
            {
                patch.Operations.Add(new CreateOperation(artifact.Id, artifact.Data));
                continue;
            }
            if (current.DataType == artifact.DataType && current.ContentHash == artifact.ContentHash)
            {
                continue;
            }
            if (resolvers is not null && current.DataType == artifact.DataType &&
                resolvers.TryGetValue(current.DataType, out var resolver))
            {
                var resolved = resolver(current.Data, artifact.Data);
                if (resolved is not null)
                {
                    if (!current.DataType.IsInstanceOfType(resolved))
                    {
                        throw new InvalidOperationException(
                            $"merge resolver for {current.DataType.Name} returned {resolved.GetType().Name}");
                    }
                    patch.Operations.Add(new UpdateOperation(artifact.Id, resolved));
                    continue;
                }
            }
            if (policy == MergePolicy.PreferOther)
            {
                patch.Operations.Add(new UpdateOperation(artifact.Id, artifact.Data));
            }
            else if (policy == MergePolicy.FailOnConflict)
            {
                throw new MergeConflictException([new MergeConflict(artifact.Id, current.ContentHash, artifact.ContentHash)]);
            }
        }
        foreach (var relation in other.Relations())
        {
            if (!merged.Relations().Contains(relation))
            {
                patch.Operations.Add(new LinkOperation(relation.SourceId, relation.RelationName, relation.TargetId));
            }
        }
        if (patch.Operations.Count > 0)
        {
            merged.ApplyPatch(patch);
        }
        return merged;
    }

    /// <summary>Creates an isolated copy for parallel explorations; artifacts are immutable.</summary>
    public Context Clone()
    {
        var copy = new Context(_time, Resources)
        {
            _artifacts = new Dictionary<string, IArtifact>(_artifacts, StringComparer.Ordinal),
            _versions = _versions.ToDictionary(
                pair => pair.Key,
                pair => new List<ArtifactVersion>(pair.Value),
                StringComparer.Ordinal),
            _deletedSnapshots = new Dictionary<string, IArtifact>(_deletedSnapshots, StringComparer.Ordinal),
            _relations = [.. _relations],
            _relationSet = new HashSet<Relation>(_relationSet),
            _staleDependents = _staleDependents.Clone(),
            _events = [.. _events],
            _commits = [.. _commits],
            _version = _version,
            _baseVersion = _baseVersion,
            _typeIndex = _typeIndex,
        };
        foreach (var id in _order)
        {
            copy.AppendOrder(id);
        }
        return copy;
    }

    /// <summary>
    /// Prunes old commit records and per-artifact version snapshots to bound
    /// long-lived session state. Active/deleted artifact payloads, relations,
    /// pending events, current version and context hashes are preserved; old
    /// checkpoints before <see cref="BaseVersion"/> are discarded and cannot be
    /// reconstructed with <see cref="At(int)"/>.
    /// </summary>
    /// <param name="keepCommits">Number of most recent commits to retain (must be &gt;= 1).</param>
    /// <param name="keepVersionsPerArtifact">Number of most recent versions to retain per artifact (must be &gt;= 1).</param>
    public void CompactHistory(int keepCommits = 100, int keepVersionsPerArtifact = 1)
    {
        if (keepCommits < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(keepCommits), "keepCommits must be >= 1");
        }
        if (keepVersionsPerArtifact < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(keepVersionsPerArtifact),
                "keepVersionsPerArtifact must be >= 1");
        }
        EnsureMutable();
        if (_commits.Count > keepCommits)
        {
            var removed = _commits.Count - keepCommits;
            _commits.RemoveRange(0, removed);
            _baseVersion += removed;
            _staleDependents = new StaleIndex();
            foreach (var commit in _commits)
            {
                _staleDependents.Add(commit);
            }
        }
        foreach (var pair in _versions)
        {
            var list = pair.Value;
            if (list.Count <= keepVersionsPerArtifact)
            {
                continue;
            }
            var keepVersions = new HashSet<int>(
                list.Skip(list.Count - keepVersionsPerArtifact).Select(record => record.Version));
            if (_artifacts.TryGetValue(pair.Key, out var active))
            {
                keepVersions.Add(active.Version);
            }
            if (_deletedSnapshots.TryGetValue(pair.Key, out var deleted))
            {
                keepVersions.Add(deleted.Version);
            }
            list.RemoveAll(record => !keepVersions.Contains(record.Version));
        }
        InvalidateTypeIndex();
    }
}
