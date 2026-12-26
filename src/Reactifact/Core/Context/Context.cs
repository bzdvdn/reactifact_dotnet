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
/// <para>
/// A context is single-writer and not thread-safe: run it from one logical
/// writer at a time. A second concurrent <see cref="Application.RunAsync(Context, Budget?, CancellationToken)"/>
/// over the same instance is rejected; use <see cref="Clone"/> or
/// <see cref="Branch"/> for isolated parallel runs. Patch application is
/// transactional and copy-on-write (cost proportional to touched artifacts,
/// versions and relations rather than total context size), so failed patches
/// and failed patch batches leave no partial state.
/// </para>
/// </remarks>
public sealed partial class Context : IReadOnlyContext
{
    private readonly TimeProvider _time;

    private Dictionary<string, IArtifact> _artifacts = new(StringComparer.Ordinal);
    private LinkedList<string> _order = new();
    private Dictionary<string, LinkedListNode<string>> _orderNodes = new(StringComparer.Ordinal);
    private Dictionary<string, List<ArtifactVersion>> _versions = new(StringComparer.Ordinal);
    private Dictionary<string, IArtifact> _deletedSnapshots = new(StringComparer.Ordinal);
    private Dictionary<Type, IReadOnlyList<IArtifact>>? _typeIndex;
    private readonly object _typeIndexGate = new();
    private List<Relation> _relations = [];
    private HashSet<Relation> _relationSet = [];
    private Dictionary<string, List<Relation>>? _relationsBySource;
    private StaleIndex _staleDependents = new();
    private List<ArtifactEvent> _events = [];
    private List<Commit> _commits = [];
    private int _version;
    private int _baseVersion;
    private int _generationScopes;
    private int _activeRun;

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

    /// <summary>Clock used by the context and runtime timestamps (injectable for deterministic hosts and tests).</summary>
    internal TimeProvider TimeProvider => _time;

    /// <inheritdoc />
    public int Version => _version;

    /// <summary>
    /// Oldest commit version still retained after <see cref="CompactHistory(int, int)"/>
    /// (0 when the full history is present). <see cref="Version"/> and context
    /// hashes continue to count all commits ever applied.
    /// </summary>
    public int BaseVersion => _baseVersion;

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
        if (!includeSubclasses)
        {
            return TypeIndex().TryGetValue(type, out var exact) ? exact : [];
        }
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

    private Dictionary<Type, IReadOnlyList<IArtifact>> TypeIndex()
    {
        var index = Volatile.Read(ref _typeIndex);
        if (index is not null)
        {
            return index;
        }
        lock (_typeIndexGate)
        {
            index = _typeIndex;
            if (index is not null)
            {
                return index;
            }
            var grouped = new Dictionary<Type, List<IArtifact>>();
            foreach (var id in _order)
            {
                var artifact = _artifacts[id];
                if (!grouped.TryGetValue(artifact.DataType, out var list))
                {
                    list = [];
                    grouped[artifact.DataType] = list;
                }
                list.Add(artifact);
            }
            index = new Dictionary<Type, IReadOnlyList<IArtifact>>(grouped.Count);
            foreach (var pair in grouped)
            {
                index[pair.Key] = Array.AsReadOnly(pair.Value.ToArray());
            }
            Volatile.Write(ref _typeIndex, index);
            return index;
        }
    }

    private void InvalidateTypeIndex() => Volatile.Write(ref _typeIndex, null);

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

    internal void BeginRun()
    {
        if (Interlocked.CompareExchange(ref _activeRun, 1, 0) != 0)
        {
            throw new InvalidOperationException(
                "Context is already being executed by another run; " +
                "use Clone() or Branch() for parallel runs over isolated state.");
        }
    }

    internal void EndRun() => Interlocked.Exchange(ref _activeRun, 0);

    private void EnsureMutable()
    {
        if (_generationScopes > 0)
        {
            throw new InvalidOperationException(
                "Context cannot be mutated while a node generation is executing; " +
                "use NodeContext effects, Changes or runtime patches instead.");
        }
    }

    private void AppendOrder(string id)
    {
        _orderNodes[id] = _order.AddLast(id);
    }

    private void RemoveOrder(string id)
    {
        if (_orderNodes.Remove(id, out var node))
        {
            _order.Remove(node);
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
        InvalidateTypeIndex();
        AppendOrder(id);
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
        InvalidateTypeIndex();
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
        InvalidateTypeIndex();
        RemoveOrder(id);
        _deletedSnapshots[id] = existing;
        _events.Add(new ArtifactEvent(EventType.ArtifactDeleted, existing.DataType, id));
        EmitStaleEvents(id);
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
}
