namespace Reactifact;

/// <summary>
/// The execution context handed to a node: resolved typed inputs, effects slot
/// and a read-only view of the generation snapshot.
/// </summary>
public sealed class NodeContext
{
    private readonly CompiledNode _node;
    private readonly ResolvedInputs _inputs;
    private readonly ArtifactEvent? _trigger;
    private readonly Dictionary<Port, string> _bindingNames;
    private readonly RuntimeResources _resources;
    private readonly Action<ProgressEvent>? _reportProgress;
    private readonly string _flowName;
    private readonly int _generation;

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
        Context = context;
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

    /// <summary>Read-only view of the context snapshot this generation reads.</summary>
    public IReadOnlyContext Context { get; }

    /// <summary>Name of the executing node.</summary>
    public string NodeName => _node.Name;

    /// <summary>The event that triggered this node run, if any.</summary>
    public ArtifactEvent? Trigger => _trigger;

    /// <summary>Effect slot for low-level planned operations.</summary>
    public Effects Effects { get; }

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
            Timestamp = DateTimeOffset.UtcNow,
        });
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
