using System.Reflection;

namespace Reactifact;

/// <summary>
/// The versioned, single source of truth of a run: immutable typed artifacts,
/// commits, provenance relations and pending events.
/// </summary>
/// <remarks>
/// Nodes only receive <see cref="IReadOnlyContext"/>. Host code may use the
/// direct mutation methods (<see cref="Create{T}"/>, <c>Update</c>,
/// <see cref="Delete"/>) for uncommitted seed/setup state; runtime transitions
/// always go through <see cref="ApplyPatch"/> and are recorded as commits.
/// </remarks>
public sealed class Context : IReadOnlyContext
{
    private readonly TimeProvider _time;

    private Dictionary<string, IArtifact> _artifacts = new(StringComparer.Ordinal);
    private List<string> _order = [];
    private Dictionary<string, List<ArtifactVersion>> _versions = new(StringComparer.Ordinal);
    private Dictionary<string, IArtifact> _deletedSnapshots = new(StringComparer.Ordinal);
    private List<Relation> _relations = [];
    private Dictionary<string, List<Relation>>? _relationsBySource;
    private Dictionary<string, List<string>>? _staleDependents;
    private List<ArtifactEvent> _events = [];
    private List<Commit> _commits = [];
    private int _version;
    private int _generationScopes;

    /// <summary>Creates an empty context using the system clock.</summary>
    public Context() : this(TimeProvider.System, null)
    {
    }

    /// <summary>Creates an empty context using the supplied time provider.</summary>
    public Context(TimeProvider timeProvider) : this(timeProvider, null)
    {
    }

    /// <summary>Creates an empty context bound to runtime resources (for example an id factory).</summary>
    public Context(RuntimeResources resources) : this(TimeProvider.System, resources)
    {
    }

    /// <summary>Creates an empty context with a time provider and optional runtime resources.</summary>
    public Context(TimeProvider timeProvider, RuntimeResources? resources)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);
        _time = timeProvider;
        Resources = resources;
    }

    /// <summary>Optional runtime resources bound to this context (used for auto-id generation).</summary>
    public RuntimeResources? Resources { get; }

    /// <inheritdoc />
    public int Version => _version;

    /// <inheritdoc />
    public string? HeadId => _commits.Count == 0 ? null : _commits[^1].Id;

    // ---------------------------------------------------------------- reads

    /// <inheritdoc />
    public IArtifact? Get(string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        return _artifacts.TryGetValue(id, out var artifact) ? artifact : null;
    }

    /// <inheritdoc />
    public Artifact<T>? Get<T>(string id)
    {
        if (!_artifacts.TryGetValue(id, out var artifact))
        {
            return null;
        }
        if (artifact is Artifact<T> typed)
        {
            return typed;
        }
        throw new ArtifactTypeMismatch(id, artifact.DataType, typeof(T));
    }

    /// <inheritdoc />
    public Artifact<T> Require<T>(string id) =>
        Get<T>(id) ?? throw new KeyNotFoundException($"artifact '{id}' not found");

    /// <inheritdoc />
    public IReadOnlyList<IArtifact> ListAll() =>
        _order.Select(id => _artifacts[id]).ToArray();

    /// <inheritdoc />
    public IReadOnlyList<IArtifact> List(Type type, bool includeSubclasses = false)
    {
        ArgumentNullException.ThrowIfNull(type);
        var result = new List<IArtifact>();
        foreach (var id in _order)
        {
            var artifact = _artifacts[id];
            if (MatchesType(artifact.DataType, type, includeSubclasses))
            {
                result.Add(artifact);
            }
        }
        return result;
    }

    /// <inheritdoc />
    public IReadOnlyList<Artifact<T>> List<T>(bool includeSubclasses = false) =>
        List(typeof(T), includeSubclasses).OfType<Artifact<T>>().ToArray();

    /// <inheritdoc />
    public Artifact<T>? Latest<T>(bool includeSubclasses = false)
    {
        var items = List<T>(includeSubclasses);
        return items.Count == 0 ? null : items[^1];
    }

    /// <inheritdoc />
    public IReadOnlyList<Artifact<PendingQuestion>> PendingQuestions() =>
        List<PendingQuestion>().Where(q => q.Data.Status == QuestionStatus.Pending).ToArray();

    /// <inheritdoc />
    public bool HasPendingQuestion() => List<PendingQuestion>().Any(q => q.Data.Status == QuestionStatus.Pending);

    /// <inheritdoc />
    public Artifact<PendingQuestion>? LatestPendingQuestion()
    {
        var items = List<PendingQuestion>().Where(q => q.Data.Status == QuestionStatus.Pending).ToArray();
        return items.Length == 0 ? null : items[^1];
    }

    /// <inheritdoc />
    public IReadOnlyList<Artifact<PendingAction>> PendingActions() =>
        List<PendingAction>().Where(action => action.Data.Status == ActionStatus.Pending).ToArray();

    /// <inheritdoc />
    public IArtifact? LastDeleted(string id) =>
        _deletedSnapshots.TryGetValue(id, out var snapshot) ? snapshot : null;

    private static bool MatchesType(Type actual, Type expected, bool includeSubclasses) =>
        actual == expected || (includeSubclasses && expected.IsAssignableFrom(actual));

    // -------------------------------------------------------------- writes

    internal IDisposable BeginGenerationScope()
    {
        _generationScopes++;
        return new GenerationScope(this);
    }

    private void EndGenerationScope()
    {
        _generationScopes--;
    }

    private void EnsureMutable()
    {
        if (_generationScopes > 0)
        {
            throw new InvalidOperationException(
                "Context cannot be mutated while a node generation is executing; " +
                "use NodeContext effects, Changes or runtime patches instead.");
        }
    }

    private sealed class GenerationScope(Context context) : IDisposable
    {
        private Context? _context = context;

        public void Dispose()
        {
            var owner = Interlocked.Exchange(ref _context, null);
            owner?.EndGenerationScope();
        }
    }

    /// <summary>
    /// Creates an artifact as uncommitted seed/setup state and emits a created
    /// event. A stable id that already exists is idempotent: the existing
    /// artifact is returned unchanged. Does not create a <see cref="Commit"/>
    /// or bump <see cref="Version"/>; use <see cref="ApplyPatch"/> for
    /// committed transitions.
    /// </summary>
    public Artifact<T> Create<T>(T data, string? id = null) where T : notnull =>
        (Artifact<T>)CreateCore(typeof(T), data, id);

    /// <summary>
    /// Creates an artifact for a runtime-known payload type (for example a
    /// deserialized seed in an HTTP adapter) under the same uncommitted seed
    /// semantics as the generic overload.
    /// </summary>
    public IArtifact Create(object data, string? id = null)
    {
        ArgumentNullException.ThrowIfNull(data);
        return CreateCore(data.GetType(), data, id);
    }

    private IArtifact CreateCore(Type type, object data, string? id)
    {
        ArgumentNullException.ThrowIfNull(data);
        EnsureMutable();
        id ??= Resources?.IdFactory is { } idFactory
            ? idFactory(ArtifactTypes.PrefixOf(type))
            : AutoIds.For(data);
        if (_artifacts.TryGetValue(id, out var existing))
        {
            if (existing.DataType == type)
            {
                return existing;
            }
            throw new ArtifactTypeMismatch(id, existing.DataType, type);
        }

        var hash = Hashing.ContentHash(data);
        var now = _time.GetUtcNow();
        var artifact = ArtifactFactory.Create(type, id, data, 1, hash, now, null);
        _artifacts[id] = artifact;
        _order.Add(id);
        _deletedSnapshots.Remove(id);
        _versions[id] = [new ArtifactVersion(id, 1, type, data, hash, null, now)];
        _events.Add(new ArtifactEvent(EventType.ArtifactCreated, type, id));
        return artifact;
    }

    /// <summary>
    /// Creates a new version of an existing artifact as uncommitted seed/setup
    /// state. Unchanged payloads are a no-op (no new version, no event). Does
    /// not create a commit; use <see cref="ApplyPatch"/> for committed changes.
    /// </summary>
    public Artifact<T> Update<T>(Artifact<T> artifact, T data, int? expectedVersion = null) =>
        Update(artifact.Id, data, expectedVersion);

    /// <summary>
    /// Creates a new version of the artifact with the given id as uncommitted
    /// seed/setup state. Unchanged payloads are a no-op.
    /// </summary>
    public Artifact<T> Update<T>(string id, T data, int? expectedVersion = null)
    {
        EnsureMutable();
        if (!_artifacts.TryGetValue(id, out var existing))
        {
            throw new KeyNotFoundException($"cannot update missing artifact '{id}'");
        }
        if (existing is not Artifact<T> typed)
        {
            throw new ArtifactTypeMismatch(id, existing.DataType, typeof(T));
        }
        if (expectedVersion is not null && existing.Version != expectedVersion)
        {
            throw new ArtifactConflict(id, expectedVersion.Value, existing.Version);
        }
        var hash = Hashing.ContentHash(data);
        if (hash == existing.ContentHash)
        {
            return typed;
        }
        var now = _time.GetUtcNow();
        var version = existing.Version + 1;
        var updated = (Artifact<T>)ArtifactFactory.Create(typeof(T), id, data!, version, hash, now, null);
        _artifacts[id] = updated;
        _versions[id].Add(new ArtifactVersion(id, version, typeof(T), data!, hash, null, now));
        _events.Add(new ArtifactEvent(EventType.ArtifactUpdated, typeof(T), id));
        EmitStaleEvents(id);
        return updated;
    }

    /// <summary>
    /// Removes an active artifact as uncommitted seed/setup state and emits a
    /// deleted event. The last snapshot stays available via <see cref="LastDeleted"/>.
    /// </summary>
    public bool Delete(string id)
    {
        EnsureMutable();
        if (!_artifacts.TryGetValue(id, out var existing))
        {
            return false;
        }
        _artifacts.Remove(id);
        _order.Remove(id);
        _deletedSnapshots[id] = existing;
        _events.Add(new ArtifactEvent(EventType.ArtifactDeleted, existing.DataType, id));
        return true;
    }

    /// <summary>
    /// Marks a pending question as resolved with the supplied answer. The next
    /// runtime pass bridges it into a typed answer artifact.
    /// </summary>
    public Artifact<PendingQuestion>? ResolveQuestion(string questionId, object answer)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(questionId);
        ArgumentNullException.ThrowIfNull(answer);
        var question = Get<PendingQuestion>(questionId);
        if (question is null)
        {
            return null;
        }
        return Update(questionId, question.Data with { Status = QuestionStatus.Resolved, Resolution = answer });
    }

    /// <summary>
    /// Resets a failed outbox action to <c>pending</c> (clearing the error) so
    /// the next runtime pass dispatches it again.
    /// </summary>
    public Artifact<PendingAction>? RetryAction(string actionId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(actionId);
        var action = Get<PendingAction>(actionId);
        if (action is null)
        {
            return null;
        }
        return Update(actionId, action.Data with { Status = ActionStatus.Pending, Error = null });
    }

    /// <summary>Queues an updated event for an existing artifact without changing it.</summary>
    public bool Touch(string artifactId)
    {
        EnsureMutable();
        if (!_artifacts.TryGetValue(artifactId, out var artifact))
        {
            return false;
        }
        _events.Add(new ArtifactEvent(EventType.ArtifactUpdated, artifact.DataType, artifactId));
        return true;
    }

    // ------------------------------------------------------ events / patch

    /// <inheritdoc />
    public IReadOnlyList<ArtifactEvent> PendingEvents => _events.ToArray();

    /// <summary>Removes and returns all pending events in FIFO order.</summary>
    public IReadOnlyList<ArtifactEvent> DrainEvents()
    {
        EnsureMutable();
        var drained = _events.ToArray();
        _events.Clear();
        return drained;
    }

    internal IReadOnlyList<ArtifactEvent> TakeEvents(Func<ArtifactEvent, bool> predicate)
    {
        EnsureMutable();
        var taken = new List<ArtifactEvent>();
        var rest = new List<ArtifactEvent>(_events.Count);
        foreach (var evt in _events)
        {
            if (predicate(evt))
            {
                taken.Add(evt);
            }
            else
            {
                rest.Add(evt);
            }
        }
        _events = rest;
        return taken;
    }

    internal void EnqueueEvent(ArtifactEvent evt)
    {
        EnsureMutable();
        _events.Add(evt);
    }

    internal void ReplaceEvents(IEnumerable<ArtifactEvent> events)
    {
        EnsureMutable();
        _events = events.ToList();
    }

    /// <summary>
    /// Applies all operations of a patch atomically and records one commit.
    /// Returns the commit, or null when every operation was a no-op.
    /// </summary>
    /// <exception cref="ArtifactConflict">An expected version did not match.</exception>
    /// <exception cref="ArtifactTypeMismatch">An id was reused with another payload type.</exception>
    /// <exception cref="KeyNotFoundException">An update targets a missing artifact.</exception>
    public Commit? ApplyPatch(Patch patch)
    {
        ArgumentNullException.ThrowIfNull(patch);
        EnsureMutable();
        var working = new Dictionary<string, IArtifact>(_artifacts, StringComparer.Ordinal);
        var order = new List<string>(_order);
        var relations = new List<Relation>(_relations);
        var deletedSnapshots = new Dictionary<string, IArtifact>(_deletedSnapshots, StringComparer.Ordinal);
        var newVersions = new Dictionary<string, List<ArtifactVersion>>(_versions, StringComparer.Ordinal);
        var clonedVersionLists = new HashSet<string>(StringComparer.Ordinal);
        var stagedEvents = new List<ArtifactEvent>();
        var writes = new List<string>();
        var writeSet = new HashSet<string>(StringComparer.Ordinal);
        var summary = new List<CommitOperation>();
        var now = _time.GetUtcNow();

        var recordedVersions = new List<(string Id, int Index)>();

        List<ArtifactVersion> EditableVersions(string artifactId)
        {
            if (!newVersions.TryGetValue(artifactId, out var list))
            {
                list = [];
                newVersions[artifactId] = list;
                clonedVersionLists.Add(artifactId);
                return list;
            }
            if (clonedVersionLists.Add(artifactId))
            {
                list = new List<ArtifactVersion>(list);
                newVersions[artifactId] = list;
            }
            return newVersions[artifactId];
        }

        void RecordVersion(ArtifactVersion version)
        {
            var list = EditableVersions(version.ArtifactId);
            recordedVersions.Add((version.ArtifactId, list.Count));
            list.Add(version);
        }

        void RecordWrite(string id)
        {
            if (writeSet.Add(id))
            {
                writes.Add(id);
            }
        }

        void EmitStaleFor(string id)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var dependent in StaleDependents(id))
            {
                if (!working.TryGetValue(dependent, out var artifact))
                {
                    continue;
                }
                if (seen.Add(dependent))
                {
                    stagedEvents.Add(new ArtifactEvent(EventType.ArtifactStale, artifact.DataType, dependent));
                }
            }
        }

        foreach (var operation in patch.Operations)
        {
            switch (operation)
            {
                case CreateOperation create:
                    {
                        var dataType = create.Data.GetType();
                        var hash = Hashing.ContentHash(create.Data);
                        if (working.TryGetValue(create.Id, out var existing))
                        {
                            if (existing.DataType != dataType)
                            {
                                throw new ArtifactTypeMismatch(create.Id, existing.DataType, dataType);
                            }
                            if (existing.ContentHash == hash)
                            {
                                continue; // identical refresh is a no-op
                            }
                            var version = existing.Version + 1;
                            var refreshed = ArtifactFactory.Create(
                                dataType, create.Id, create.Data, version, hash, now, patch.Author);
                            working[create.Id] = refreshed;
                            RecordVersion(new ArtifactVersion(create.Id, version, dataType, create.Data, hash, null, now));
                            stagedEvents.Add(new ArtifactEvent(EventType.ArtifactUpdated, dataType, create.Id));
                            EmitStaleFor(create.Id);
                            RecordWrite(create.Id);
                            summary.Add(new CommitOperation("refresh", create.Id, ArtifactTypes.IdOf(dataType), hash));
                        }
                        else
                        {
                            var created = ArtifactFactory.Create(
                                dataType, create.Id, create.Data, 1, hash, now, patch.Author);
                            working[create.Id] = created;
                            order.Add(create.Id);
                            deletedSnapshots.Remove(create.Id);
                            RecordVersion(new ArtifactVersion(create.Id, 1, dataType, create.Data, hash, null, now));
                            stagedEvents.Add(new ArtifactEvent(EventType.ArtifactCreated, dataType, create.Id));
                            RecordWrite(create.Id);
                            summary.Add(new CommitOperation("create", create.Id, ArtifactTypes.IdOf(dataType), hash));
                        }
                        break;
                    }
                case UpdateOperation update:
                    {
                        if (!working.TryGetValue(update.Id, out var existing))
                        {
                            throw new KeyNotFoundException($"cannot update missing artifact '{update.Id}'");
                        }
                        var dataType = update.Data.GetType();
                        if (existing.DataType != dataType)
                        {
                            throw new ArtifactTypeMismatch(update.Id, existing.DataType, dataType);
                        }
                        if (update.ExpectedVersion is not null && existing.Version != update.ExpectedVersion)
                        {
                            throw new ArtifactConflict(update.Id, update.ExpectedVersion.Value, existing.Version);
                        }
                        var hash = Hashing.ContentHash(update.Data);
                        if (hash == existing.ContentHash)
                        {
                            continue;
                        }
                        var version = existing.Version + 1;
                        var refreshed = ArtifactFactory.Create(
                            dataType, update.Id, update.Data, version, hash, now, patch.Author);
                        working[update.Id] = refreshed;
                        RecordVersion(new ArtifactVersion(update.Id, version, dataType, update.Data, hash, null, now));
                        stagedEvents.Add(new ArtifactEvent(EventType.ArtifactUpdated, dataType, update.Id));
                        EmitStaleFor(update.Id);
                        RecordWrite(update.Id);
                        summary.Add(new CommitOperation("update", update.Id, ArtifactTypes.IdOf(dataType), hash));
                        break;
                    }
                case DeleteOperation delete:
                    {
                        if (!working.TryGetValue(delete.Id, out var existing))
                        {
                            continue;
                        }
                        working.Remove(delete.Id);
                        order.Remove(delete.Id);
                        deletedSnapshots[delete.Id] = existing;
                        stagedEvents.Add(new ArtifactEvent(EventType.ArtifactDeleted, existing.DataType, delete.Id));
                        RecordWrite(delete.Id);
                        summary.Add(new CommitOperation("delete", delete.Id, ArtifactTypes.IdOf(existing.DataType),
                            existing.ContentHash));
                        break;
                    }
                case LinkOperation link:
                    {
                        var relation = new Relation(link.SourceId, link.Relation, link.TargetId);
                        if (relations.Contains(relation))
                        {
                            continue;
                        }
                        relations.Add(relation);
                        summary.Add(new CommitOperation("link", link.SourceId, Relation: link.Relation,
                            TargetId: link.TargetId));
                        break;
                    }
                case UnlinkOperation unlink:
                    {
                        var removed = relations.RemoveAll(r =>
                            r.SourceId == unlink.SourceId &&
                            (unlink.Relation is null || r.RelationName == unlink.Relation) &&
                            (unlink.TargetId is null || r.TargetId == unlink.TargetId));
                        if (removed > 0)
                        {
                            summary.Add(new CommitOperation("unlink", unlink.SourceId, Relation: unlink.Relation,
                                TargetId: unlink.TargetId));
                        }
                        break;
                    }
            }
        }

        if (summary.Count == 0)
        {
            return null;
        }

        var versionNumber = _version + 1;
        var parent = HeadId;
        var reads = patch.Reads.Distinct(StringComparer.Ordinal).OrderBy(x => x, StringComparer.Ordinal).ToArray();
        var descriptor = new Dictionary<string, object?>
        {
            ["parent"] = parent,
            ["version"] = versionNumber,
            ["author"] = patch.Author,
            ["reads"] = reads,
            ["writes"] = writes.ToArray(),
            ["operations"] = summary.Select(o => new Dictionary<string, object?>
            {
                ["kind"] = o.Kind,
                ["id"] = o.ArtifactId,
                ["type"] = o.TypeId,
                ["sha256"] = o.ContentHash,
                ["relation"] = o.Relation,
                ["target"] = o.TargetId,
            }).ToArray(),
        };
        var commitId = "c:" + Hashing.ShortHash(descriptor, 16);
        foreach (var (id, index) in recordedVersions)
        {
            var list = newVersions[id];
            list[index] = list[index] with { CommitId = commitId };
        }

        _artifacts = working;
        _order = order;
        _relations = relations;
        _relationsBySource = null;
        _staleDependents = null;
        _deletedSnapshots = deletedSnapshots;
        _versions = newVersions;
        _version = versionNumber;
        _events.AddRange(stagedEvents);
        _commits.Add(new Commit(commitId, parent, versionNumber, patch.Author, reads, writes,
            summary, now));
        return _commits[^1];
    }

    /// <summary>
    /// Applies a generation of patches atomically: either every non-null patch
    /// commits or the context stays untouched. Returns commits aligned with the
    /// input patches (null for skipped/no-op entries).
    /// </summary>
    internal Commit?[] ApplyPatches(IReadOnlyList<Patch?> patches)
    {
        EnsureMutable();
        if (patches.Count == 0)
        {
            return [];
        }
        var working = Clone();
        var results = new Commit?[patches.Count];
        for (var i = 0; i < patches.Count; i++)
        {
            if (patches[i] is { Operations.Count: > 0 } patch)
            {
                results[i] = working.ApplyPatch(patch);
            }
        }
        _artifacts = working._artifacts;
        _order = working._order;
        _versions = working._versions;
        _deletedSnapshots = working._deletedSnapshots;
        _relations = working._relations;
        _relationsBySource = null;
        _staleDependents = null;
        _events = working._events;
        _commits = working._commits;
        _version = working._version;
        return results;
    }

    private void EmitStaleEvents(string id)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var dependent in StaleDependents(id))
        {
            if (!_artifacts.TryGetValue(dependent, out var artifact))
            {
                continue;
            }
            if (seen.Add(dependent))
            {
                _events.Add(new ArtifactEvent(EventType.ArtifactStale, artifact.DataType, dependent));
            }
        }
    }

    // -------------------------------------------------------- provenance

    /// <summary>Adds a provenance edge idempotently.</summary>
    public Relation Link(string sourceId, string relation, string targetId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceId);
        ArgumentException.ThrowIfNullOrWhiteSpace(relation);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetId);
        EnsureMutable();
        var edge = new Relation(sourceId, relation, targetId);
        if (!_relations.Contains(edge))
        {
            _relations.Add(edge);
            _relationsBySource = null;
        }
        return edge;
    }

    /// <summary>Removes provenance edges matching the source and optional filters.</summary>
    public int Unlink(string sourceId, string? relation = null, string? targetId = null)
    {
        EnsureMutable();
        var removed = _relations.RemoveAll(r =>
            r.SourceId == sourceId &&
            (relation is null || r.RelationName == relation) &&
            (targetId is null || r.TargetId == targetId));
        if (removed > 0)
        {
            _relationsBySource = null;
        }
        return removed;
    }

    /// <inheritdoc />
    public IReadOnlyList<Relation> Relations(string? sourceId = null, string? relation = null,
        string? targetId = null)
    {
        var candidates = sourceId is not null ? SourceRelations(sourceId) : _relations;
        return candidates
            .Where(r =>
                (sourceId is null || r.SourceId == sourceId) &&
                (relation is null || r.RelationName == relation) &&
                (targetId is null || r.TargetId == targetId))
            .ToArray();
    }

    private List<Relation> SourceRelations(string sourceId)
    {
        if (_relationsBySource is null)
        {
            var index = new Dictionary<string, List<Relation>>(StringComparer.Ordinal);
            foreach (var edge in _relations)
            {
                if (!index.TryGetValue(edge.SourceId, out var list))
                {
                    list = [];
                    index[edge.SourceId] = list;
                }
                list.Add(edge);
            }
            _relationsBySource = index;
        }
        return _relationsBySource.TryGetValue(sourceId, out var found) ? found : [];
    }

    private List<string> StaleDependents(string artifactId)
    {
        if (_staleDependents is null)
        {
            var index = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            foreach (var commit in _commits)
            {
                foreach (var read in commit.Reads)
                {
                    if (!index.TryGetValue(read, out var dependents))
                    {
                        dependents = [];
                        index[read] = dependents;
                    }
                    foreach (var dependent in commit.Writes)
                    {
                        if (dependent != read && !dependents.Contains(dependent, StringComparer.Ordinal))
                        {
                            dependents.Add(dependent);
                        }
                    }
                }
            }
            _staleDependents = index;
        }
        return _staleDependents.TryGetValue(artifactId, out var found) ? found : [];
    }

    /// <inheritdoc />
    public IReadOnlyList<Relation> Incoming(string targetId, string? relation = null) =>
        Relations(targetId: targetId, relation: relation);

    /// <inheritdoc />
    public IReadOnlyList<IArtifact> Related(string sourceId, string? relation = null)
    {
        var result = new List<IArtifact>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var edge in Relations(sourceId: sourceId, relation: relation))
        {
            if (_artifacts.TryGetValue(edge.TargetId, out var artifact) && seen.Add(edge.TargetId))
            {
                result.Add(artifact);
            }
        }
        return result;
    }

    /// <inheritdoc />
    public IReadOnlyList<IArtifact> IncomingArtifacts(string targetId, string? relation = null) =>
        Relations(targetId: targetId, relation: relation)
            .Select(r => _artifacts.TryGetValue(r.SourceId, out var a) ? a : null)
            .Where(a => a is not null)
            .Cast<IArtifact>()
            .DistinctBy(a => a.Id)
            .ToArray();

    /// <inheritdoc />
    public IReadOnlyList<ProvenanceStep> Why(IArtifact artifact, IEnumerable<string>? relations = null,
        int? maxDepth = null)
    {
        ArgumentNullException.ThrowIfNull(artifact);
        return Why(artifact.Id, relations, maxDepth);
    }

    /// <inheritdoc />
    public IReadOnlyList<ProvenanceStep> Why(string artifactId, IEnumerable<string>? relations = null,
        int? maxDepth = null)
    {
        var allowed = relations is null ? null : new HashSet<string>(relations, StringComparer.Ordinal);
        var result = new List<ProvenanceStep>();
        var seen = new HashSet<string>(StringComparer.Ordinal) { artifactId };
        var queue = new Queue<(string Id, int Depth)>();
        queue.Enqueue((artifactId, 0));
        while (queue.Count > 0)
        {
            var (current, depth) = queue.Dequeue();
            if (maxDepth is not null && depth >= maxDepth)
            {
                continue;
            }
            foreach (var edge in SourceRelations(current))
            {
                if (allowed is not null && !allowed.Contains(edge.RelationName))
                {
                    continue;
                }
                if (!_artifacts.TryGetValue(edge.TargetId, out var target))
                {
                    continue;
                }
                result.Add(new ProvenanceStep(edge.RelationName, target, depth + 1));
                if (seen.Add(edge.TargetId))
                {
                    queue.Enqueue((edge.TargetId, depth + 1));
                }
            }
        }
        return result;
    }

    /// <inheritdoc />
    public IReadOnlyList<string> Sources(IArtifact artifact, IEnumerable<string>? relations = null,
        int? maxDepth = null)
    {
        ArgumentNullException.ThrowIfNull(artifact);
        var found = new List<string>();
        var items = new List<IArtifact> { artifact };
        items.AddRange(Why(artifact, relations, maxDepth).Select(step => step.Artifact));
        foreach (var item in items)
        {
            var locator = LocatorOf(item.Data);
            if (!string.IsNullOrEmpty(locator) && !found.Contains(locator, StringComparer.Ordinal))
            {
                found.Add(locator);
            }
        }
        return found;
    }

    private static string? LocatorOf(object data)
    {
        var property = data.GetType().GetProperty("Locator", BindingFlags.Public | BindingFlags.Instance);
        return property?.PropertyType == typeof(string) ? property.GetValue(data) as string : null;
    }

    /// <inheritdoc />
    public IReadOnlyList<Relation> DanglingRelations() =>
        _relations.Where(r => !_artifacts.ContainsKey(r.SourceId) || !_artifacts.ContainsKey(r.TargetId))
            .ToArray();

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
        RuntimeResources? resources = null)
    {
        var context = new Context(timeProvider, resources)
        {
            _order = artifacts.Select(a => a.Id).ToList(),
            _versions = versions.ToDictionary(
                pair => pair.Key,
                pair => new List<ArtifactVersion>(pair.Value),
                StringComparer.Ordinal),
            _deletedSnapshots = new Dictionary<string, IArtifact>(deletedSnapshots, StringComparer.Ordinal),
            _relations = [.. relations],
            _events = [.. events],
            _commits = [.. commits],
            _version = version,
        };
        context._artifacts = new Dictionary<string, IArtifact>(StringComparer.Ordinal);
        foreach (var artifact in artifacts)
        {
            context._artifacts[artifact.Id] = artifact;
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
        if (version < 0 || version > _version)
        {
            throw new ArgumentOutOfRangeException(nameof(version), version,
                $"version must be between 0 and {_version}");
        }
        if (version == _version)
        {
            var copy = Clone();
            copy._events.Clear();
            return copy;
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
            _order = [.. _order],
            _versions = _versions.ToDictionary(
                pair => pair.Key,
                pair => new List<ArtifactVersion>(pair.Value),
                StringComparer.Ordinal),
            _deletedSnapshots = new Dictionary<string, IArtifact>(_deletedSnapshots, StringComparer.Ordinal),
            _relations = [.. _relations],
            _events = [.. _events],
            _commits = [.. _commits],
            _version = _version,
        };
        return copy;
    }
}
