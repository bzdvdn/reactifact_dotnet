namespace Reactifact;

/// <summary>
/// The execution context handed to a node: resolved typed inputs, effects slot
/// and a read-only view of the generation snapshot.
/// </summary>
public class NodeContext
{
    private readonly CompiledNode _node;
    private readonly ResolvedInputs _inputs;
    private readonly ArtifactEvent? _trigger;
    private readonly Dictionary<Port, string> _bindingNames;
    private readonly RuntimeResources _resources;
    private readonly Action<ProgressEvent>? _reportProgress;
    private readonly string _flowName;
    private readonly int _generation;
    private readonly IReadOnlyContext _context;
    private readonly TimeProvider _time;
    private readonly List<IArtifact> _implicitReads = [];

    internal NodeContext(
        Context context,
        CompiledNode node,
        ArtifactEvent? trigger,
        ResolvedInputs inputs,
        Effects effects,
        CancellationToken cancellationToken,
        RuntimeResources? resources = null,
        Action<ProgressEvent>? reportProgress = null,
        string? flowName = null,
        int generation = 0)
    {
        _reportProgress = reportProgress;
        _flowName = flowName ?? "";
        _generation = generation;
        _context = new ReadOnlyContextView(context);
        _time = context.TimeProvider;
        _node = node;
        _trigger = trigger;
        _inputs = inputs;
        Effects = effects;
        CancellationToken = cancellationToken;
        _resources = resources ?? new RuntimeResources();
        _bindingNames = new Dictionary<Port, string>(ReferenceEqualityComparer.Instance);
        foreach (var binding in node.Bindings)
        {
            _bindingNames[binding.Value] = binding.Key;
        }
    }

    internal NodeContext(NodeContext source)
    {
        ArgumentNullException.ThrowIfNull(source);
        _context = source._context;
        _time = source._time;
        _node = source._node;
        _trigger = source._trigger;
        _inputs = source._inputs;
        Effects = source.Effects;
        CancellationToken = source.CancellationToken;
        _resources = source._resources;
        _implicitReads = source._implicitReads;
        _bindingNames = source._bindingNames;
        _reportProgress = source._reportProgress;
        _flowName = source._flowName;
        _generation = source._generation;
    }

    /// <summary>Read-only view of the context snapshot this generation reads.</summary>
    public IReadOnlyContext Context => _context;

    /// <summary>Name of the executing node.</summary>
    public string NodeName => _node.Name;

    /// <summary>The event that triggered this node run, if any.</summary>
    public ArtifactEvent? Trigger => _trigger;

    /// <summary>Effect slot for low-level planned operations.</summary>
    public Effects Effects { get; }

    /// <summary>High-level changes collaborator for producing multiple artifacts or links.</summary>
    public Changes Changes => new(this);

    /// <summary>Cancellation token cancelled on timeout or on a sibling's fail-loud error.</summary>
    public CancellationToken CancellationToken { get; }

    /// <summary>Typed resources registry and fallback services available to this node.</summary>
    public RuntimeResources Resources => _resources;

    /// <summary>
    /// Publishes an ephemeral progress status for live UIs (never committed to
    /// the context). The C# counterpart of Python's injected <c>Progress</c>
    /// collaborator.
    /// </summary>
    /// <param name="message">Human-readable status text.</param>
    /// <param name="kind">Event kind; <see cref="ProgressKind.Status"/> by default.</param>
    /// <param name="data">Optional structured details (tool, group, model, ...).</param>
    public void Progress(
        string message,
        ProgressKind kind = ProgressKind.Status,
        IReadOnlyDictionary<string, object?>? data = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        _reportProgress?.Invoke(new ProgressEvent
        {
            Kind = kind,
            Flow = _flowName,
            Generation = _generation,
            Node = NodeName,
            Stage = _node.Stage?.Name,
            Message = message,
            Data = data,
            Timestamp = _time.GetUtcNow(),
        });
    }

    internal IReadOnlyList<IArtifact> ImplicitReads => _implicitReads;

    /// <summary>
    /// Resolves an implicit typed artifact dependency from the current context
    /// snapshot (Python implicit typed-input injection). The triggering
    /// artifact is preferred when its payload matches <typeparamref name="T"/>,
    /// otherwise the latest matching artifact in the node's scope is used.
    /// Returns null when no matching artifact exists.
    /// </summary>
    public Artifact<T>? TryResolveImplicit<T>(bool unscoped = false)
    {
        var artifact = ResolveImplicitArtifact(typeof(T), unscoped);
        if (artifact is null)
        {
            return null;
        }
        if (artifact is Artifact<T> typed)
        {
            return typed;
        }
        throw new InvalidOperationException(
            $"node '{NodeName}': implicit input is {artifact.DataType.Name}, not {typeof(T).Name}");
    }

    /// <summary>Resolves all implicit typed artifacts of <typeparamref name="T"/> in the node scope.</summary>
    public IReadOnlyList<Artifact<T>> ResolveImplicitMany<T>(bool unscoped = false)
    {
        var artifacts = ResolveImplicitArtifacts(typeof(T), unscoped);
        var result = new List<Artifact<T>>(artifacts.Count);
        foreach (var artifact in artifacts)
        {
            if (artifact is Artifact<T> typed)
            {
                result.Add(typed);
            }
            else
            {
                throw new InvalidOperationException(
                    $"node '{NodeName}': implicit input is {artifact.DataType.Name}, not {typeof(T).Name}");
            }
        }
        return result;
    }

    /// <summary>Resolves an implicit artifact of any payload type in the node scope.</summary>
    public IArtifact? TryResolveImplicitAny(bool unscoped = false)
    {
        var (scope, value, scoped) = ResolveImplicitScope(unscoped);
        var triggerArtifact = TriggerArtifact();
        if (triggerArtifact is not null && MatchesImplicitScope(scope, value, scoped, triggerArtifact))
        {
            RecordImplicitRead(triggerArtifact);
            return triggerArtifact;
        }
        var all = _context.ListAll();
        for (var i = all.Count - 1; i >= 0; i--)
        {
            if (MatchesImplicitScope(scope, value, scoped, all[i]))
            {
                RecordImplicitRead(all[i]);
                return all[i];
            }
        }
        return null;
    }

    internal IArtifact? ResolveImplicitArtifact(Type payloadType, bool unscoped)
    {
        ArgumentNullException.ThrowIfNull(payloadType);
        var (scope, value, scoped) = ResolveImplicitScope(unscoped);
        var triggerArtifact = TriggerArtifact();
        if (triggerArtifact is not null
            && triggerArtifact.Data is not null
            && payloadType.IsInstanceOfType(triggerArtifact.Data)
            && MatchesImplicitScope(scope, value, scoped, triggerArtifact))
        {
            RecordImplicitRead(triggerArtifact);
            return triggerArtifact;
        }
        var candidates = _context.List(payloadType);
        for (var i = candidates.Count - 1; i >= 0; i--)
        {
            if (MatchesImplicitScope(scope, value, scoped, candidates[i]))
            {
                RecordImplicitRead(candidates[i]);
                return candidates[i];
            }
        }
        return null;
    }

    internal IReadOnlyList<IArtifact> ResolveImplicitArtifacts(Type payloadType, bool unscoped)
    {
        ArgumentNullException.ThrowIfNull(payloadType);
        var (scope, value, scoped) = ResolveImplicitScope(unscoped);
        var result = new List<IArtifact>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var candidate in _context.List(payloadType))
        {
            if (MatchesImplicitScope(scope, value, scoped, candidate) && seen.Add(candidate.Id))
            {
                result.Add(candidate);
                RecordImplicitRead(candidate);
            }
        }
        var triggerArtifact = TriggerArtifact();
        if (triggerArtifact is not null
            && triggerArtifact.Data is not null
            && payloadType.IsInstanceOfType(triggerArtifact.Data)
            && MatchesImplicitScope(scope, value, scoped, triggerArtifact)
            && seen.Add(triggerArtifact.Id))
        {
            result.Add(triggerArtifact);
            RecordImplicitRead(triggerArtifact);
        }
        return result;
    }

    private (Scope? Scope, object? Value, bool Scoped) ResolveImplicitScope(bool unscoped)
    {
        if (unscoped || _node.Scope is not { } scope)
        {
            return (null, null, false);
        }
        var triggerArtifact = TriggerArtifact();
        if (triggerArtifact is null)
        {
            return (scope, null, false);
        }
        return (scope, ScopeValues.Value(scope, triggerArtifact), true);
    }

    private IArtifact? TriggerArtifact()
    {
        if (_trigger is null)
        {
            return null;
        }
        return _trigger.Type == EventType.ArtifactDeleted
            ? _context.LastDeleted(_trigger.ArtifactId)
            : _context.Get(_trigger.ArtifactId);
    }

    private static bool MatchesImplicitScope(
        Scope? scope,
        object? value,
        bool scoped,
        IArtifact artifact) =>
        !scoped || scope is null || ScopeValues.Matches(scope, artifact, value);

    private void RecordImplicitRead(IArtifact artifact)
    {
        lock (_implicitReads)
        {
            if (!_implicitReads.Any(existing => string.Equals(existing.Id, artifact.Id, StringComparison.Ordinal)))
            {
                _implicitReads.Add(artifact);
            }
        }
    }

    /// <summary>Resolves a registered collaborator service, or null when it is not registered.</summary>
    public T? TryGetService<T>() where T : class => _resources.Resolve<T>();

    /// <summary>Resolves a required collaborator service from the application service provider.</summary>
    /// <exception cref="MissingResourceException">No service of <typeparamref name="T"/> is registered.</exception>
    public T GetService<T>() where T : class => _resources.Require<T>();

    /// <summary>Returns a resolved input by binding name, or null when absent.</summary>
    /// <exception cref="InvalidOperationException">The input resolved to another payload type.</exception>
    public Artifact<T>? TryGet<T>(string input)
    {
        var artifact = _inputs.Latest(input);
        if (artifact is null)
        {
            return null;
        }
        if (artifact is Artifact<T> typed)
        {
            return typed;
        }
        throw new InvalidOperationException(
            $"node '{NodeName}': input '{input}' is {artifact.DataType.Name}, not {typeof(T).Name}");
    }

    /// <summary>Returns a resolved input by the exact port instance used in the node inputs.</summary>
    public Artifact<T>? TryGet<T>(Port port) => TryGet<T>(NameOf(port));

    /// <summary>Returns a required resolved input by binding name.</summary>
    /// <exception cref="MissingInputException">The input is absent.</exception>
    public Artifact<T> Get<T>(string input) =>
        TryGet<T>(input) ?? throw new MissingInputException(NodeName, input, typeof(T));

    /// <summary>Returns a required resolved input by the exact port instance used in the node inputs.</summary>
    public Artifact<T> Get<T>(Port port) => Get<T>(NameOf(port));

    /// <summary>Returns all artifacts resolved for a many-valued input.</summary>
    public IReadOnlyList<Artifact<T>> GetAll<T>(string input)
    {
        var artifacts = _inputs.All(input);
        var result = new List<Artifact<T>>(artifacts.Count);
        foreach (var artifact in artifacts)
        {
            if (artifact is Artifact<T> typed)
            {
                result.Add(typed);
            }
            else
            {
                throw new InvalidOperationException(
                    $"node '{NodeName}': input '{input}' is {artifact.DataType.Name}, not {typeof(T).Name}");
            }
        }
        return result;
    }

    /// <summary>Returns all artifacts resolved for a many-valued input bound to a port.</summary>
    public IReadOnlyList<Artifact<T>> GetAll<T>(Port port) => GetAll<T>(NameOf(port));

    /// <summary>Returns the latest resolved artifact for any-typed input.</summary>
    public IArtifact? GetAny(string input) => _inputs.Latest(input);

    /// <summary>Returns all resolved artifacts for any-typed many input.</summary>
    public IReadOnlyList<IArtifact> GetAllAny(string input) => _inputs.All(input);

    /// <summary>Returns the payload of a required resolved input.</summary>
    public T Value<T>(string input) => Get<T>(input).Data;

    /// <summary>Returns the payload of a required resolved input bound to a port.</summary>
    public T Value<T>(Port port) => Value<T>(NameOf(port));

    /// <summary>True when the port bound to <paramref name="input"/> matched the trigger event.</summary>
    public bool IsTriggeredBy(string input)
    {
        if (_trigger is null)
        {
            return false;
        }
        foreach (var binding in _node.Bindings)
        {
            if (binding.Key == input && binding.Value.IsTrigger &&
                binding.Value.MatchesEvent(_trigger, Context))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>A no-op node result that can be returned with effects or interaction helpers.</summary>
    public NodeOutput None => NodeOutput.None;

    /// <summary>Creates or refreshes an artifact through this node's effect slot.</summary>
    public EffectHandle<T> Create<T>(T data, string? id = null) => Effects.Create(data, id);

    /// <summary>Updates an existing artifact through this node's effect slot.</summary>
    public Effects Update<T>(string id, T data, int? expectedVersion = null) =>
        Effects.Update(id, data, expectedVersion);

    /// <summary>Updates an existing artifact handle through this node's effect slot.</summary>
    public Effects Update<T>(Artifact<T> artifact, T data, int? expectedVersion = null) =>
        Effects.Update(artifact, data, expectedVersion);

    /// <summary>Deletes an artifact by id through this node's effect slot.</summary>
    public Effects Delete(string id) => Effects.Delete(id);

    /// <summary>Deletes an artifact through this node's effect slot.</summary>
    public Effects Delete(IArtifact artifact) => Effects.Delete(artifact);

    /// <summary>Adds a provenance link through this node's effect slot.</summary>
    public Effects Link(string sourceId, string relation, string targetId) =>
        Effects.Link(sourceId, relation, targetId);

    /// <summary>Adds a provenance link to an artifact through this node's effect slot.</summary>
    public Effects Link(string sourceId, string relation, IArtifact target) =>
        Effects.Link(sourceId, relation, target);

    /// <summary>Removes matching provenance links through this node's effect slot.</summary>
    public Effects Unlink(string sourceId, string? relation = null, string? targetId = null) =>
        Effects.Unlink(sourceId, relation, targetId);

    /// <summary>Creates a typed output result with an optional explicit id.</summary>
    public NodeOutput<T> Output<T>(T data, string? id = null) => NodeOutput.Create(data, id);

    internal void CreateQuestion<TAnswer>(
        string question,
        QuestionKind kind,
        IReadOnlyDictionary<string, object?>? notes,
        string? id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(question);
        var pending = new PendingQuestion
        {
            Question = question,
            Kind = string.IsNullOrEmpty(kind.Value) ? QuestionKind.General : kind,
            AnswerTypeId = ArtifactTypes.IdOf(typeof(TAnswer)),
            Notes = notes,
            Status = QuestionStatus.Pending,
        };
        Effects.Create(pending, id ?? ReturnId(pending));
    }

    /// <summary>
    /// Records a typed outbox intent via this node's effect slot (idempotent
    /// per key). The node may continue and return its normal output.
    /// </summary>
    /// <param name="payload">Typed action payload.</param>
    /// <param name="idempotencyKey">Stable key that makes dispatch safe to retry.</param>
    /// <param name="kind">Dispatcher routing kind; defaults to the payload type prefix.</param>
    /// <param name="id">Optional explicit action artifact id.</param>
    public EffectHandle<PendingAction>? Outbox<TPayload>(
        TPayload payload,
        string idempotencyKey,
        string? kind = null,
        string? id = null) where TPayload : notnull
    {
        ArgumentNullException.ThrowIfNull(payload);
        ArgumentException.ThrowIfNullOrWhiteSpace(idempotencyKey);
        if (kind is not null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(kind);
        }
        var action = new PendingAction
        {
            IdempotencyKey = idempotencyKey,
            Kind = kind ?? ArtifactTypes.PrefixOf(typeof(TPayload)),
            Payload = payload,
            PayloadType = ArtifactTypes.IdOf(typeof(TPayload)),
            Status = ActionStatus.Pending,
            Attempts = 0,
        };
        return Effects.CreateOnce(action, id ?? $"action:{idempotencyKey}");
    }

    /// <summary>
    /// Creates an <see cref="IProgress{T}"/> adapter that forwards status
    /// messages to <see cref="Progress"/>. Pass it into domain functions or
    /// services so they can report several progress steps without referencing
    /// Reactifact directly (the standard .NET <c>IProgress&lt;string&gt;</c> is enough).
    /// </summary>
    /// <param name="kind">Progress kind applied to every forwarded message.</param>
    /// <param name="data">Optional structured details attached to every event.</param>
    public IProgress<string> AsProgress(
        ProgressKind kind = ProgressKind.Status,
        IReadOnlyDictionary<string, object?>? data = null) =>
        new NodeProgressAdapter(this, kind, data);

    internal ResolvedInputs Inputs => _inputs;

    private sealed class NodeProgressAdapter(
        NodeContext owner,
        ProgressKind kind,
        IReadOnlyDictionary<string, object?>? data) : IProgress<string>
    {
        public void Report(string value) => owner.Progress(value, kind, data);
    }

    internal string ReturnId(object data)
    {
        if (_trigger is not null)
        {
            var prefix = ArtifactTypes.PrefixOf(data.GetType());
            return $"{prefix}:{_trigger.ArtifactId}:{Hashing.ShortHash(data)}";
        }
        return AutoIds.For(data);
    }

    private string NameOf(Port port)
    {
        ArgumentNullException.ThrowIfNull(port);
        return _bindingNames.TryGetValue(port, out var name)
            ? name
            : throw new InvalidOperationException(
                $"node '{NodeName}': the port is not bound in this node's inputs; " +
                "pass the same port instance used in the inputs dictionary");
    }
}
