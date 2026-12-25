namespace Reactifact;

/// <summary>
/// The authoring surface: typed inputs, nodes, ports and optional stages.
/// <see cref="Compile"/> validates the wiring and returns an immutable
/// <see cref="CompiledFlow"/>; <see cref="BuildApplication"/> wraps it into an
/// executable <see cref="Application"/>.
/// </summary>
public sealed class Flow
{
    private readonly List<NodeSpec> _nodes = [];
    private readonly List<FlowStage> _stages = [];
    private readonly List<Port> _inputs = [];
    private readonly List<Port> _outputs = [];
    private int _nextJoinId;

    /// <summary>Creates a named flow.</summary>
    /// <param name="name">Flow name shown in contracts and diagnostics.</param>
    public Flow(string name = "flow")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Name = name;
    }

    /// <summary>The flow name shown in contracts and diagnostics.</summary>
    public string Name { get; }

    /// <summary>Stage builders declared on this flow, in declaration order.</summary>
    public IReadOnlyList<FlowStage> StageBuilders => _stages;

    internal IReadOnlyList<NodeSpec> FlatNodes => _nodes;

    internal IReadOnlyList<Port> Inputs => _inputs;

    internal IReadOnlyList<Port> Outputs => _outputs;

    // ------------------------------------------------------------- inputs

    /// <summary>Declares a typed external input (the seed artifacts of the flow).</summary>
    /// <param name="name">Optional human-readable input name for contracts.</param>
    public Port<T> Input<T>(string? name = null)
    {
        var port = new Port<T>(new PortState
        {
            Flow = this,
            ArtifactType = typeof(T),
            ValueType = typeof(T),
            Event = PortEvent.Created,
            IsTrigger = true,
            IsInput = true,
            Name = name,
        });
        _inputs.Add(port);
        return port;
    }

    /// <summary>
    /// Declares a non-input observation port that wakes on created/updated
    /// artifacts of <typeparamref name="T"/> at any point in the run. Useful
    /// for recipes that need to resume when a bridge or external node commits
    /// an artifact type that is not part of the flow inputs.
    /// </summary>
    /// <param name="name">Optional human-readable port name for contracts.</param>
    public Port<T> Watch<T>(string? name = null) =>
        new(new PortState
        {
            Flow = this,
            ArtifactType = typeof(T),
            ValueType = typeof(T),
            Event = PortEvent.Changed,
            IsTrigger = true,
            Name = name,
        });

    // -------------------------------------------------------------- nodes

    /// <summary>Registers a synchronous node. The lambda may return <typeparamref name="TOut"/> directly.</summary>
    /// <param name="name">Unique node name inside the flow.</param>
    /// <param name="compute">Node body receiving resolved inputs.</param>
    /// <param name="inputs">Input bindings from name to source port.</param>
    /// <param name="provenance">Default relation from triggering inputs to produced artifacts; null disables it.</param>
    /// <param name="priority">Lower values run and commit first within a generation.</param>
    /// <param name="scope">Optional payload field used to correlate inputs with the trigger artifact.</param>
    /// <param name="expectations">Optional typed expectations checked on artifacts produced by this node before commit.</param>
    /// <param name="onExpectationViolation">Whether a failed expectation blocks the commit or only records a result artifact.</param>
    public NodeHandle<TOut> Node<TOut>(
        string name,
        Func<NodeContext<TOut>, NodeOutput<TOut>> compute,
        IReadOnlyDictionary<string, Port>? inputs = null,
        string? provenance = Relations.DerivedFrom,
        int priority = 0,
        Scope? scope = null,
        IReadOnlyList<Expectation>? expectations = null,
        ExpectationAction onExpectationViolation = ExpectationAction.Block)
    {
        ArgumentNullException.ThrowIfNull(compute);
        return RegisterNode<TOut>(name, inputs, provenance, priority, null, scope,
            ctx => Task.FromResult((NodeOutput)compute(new NodeContext<TOut>(ctx))),
            expectations, onExpectationViolation);
    }

    /// <summary>
    /// Registers an asynchronous node. The lambda may return <typeparamref name="TOut"/>
    /// directly, a typed <see cref="NodeOutput{T}"/>, or a generic <see cref="NodeOutput"/>
    /// such as the result of <c>NodeContext&lt;TOut&gt;.Ask&lt;TAnswer&gt;</c>.
    /// </summary>
    /// <param name="name">Unique node name inside the flow.</param>
    /// <param name="compute">Asynchronous node body receiving resolved inputs.</param>
    /// <param name="inputs">Input bindings from name to source port.</param>
    /// <param name="provenance">Default relation from triggering inputs to produced artifacts; null disables it.</param>
    /// <param name="priority">Lower values run and commit first within a generation.</param>
    /// <param name="scope">Optional payload field used to correlate inputs with the trigger artifact.</param>
    /// <param name="expectations">Optional typed expectations checked on artifacts produced by this node before commit.</param>
    /// <param name="onExpectationViolation">Whether a failed expectation blocks the commit or only records a result artifact.</param>
    public NodeHandle<TOut> Node<TOut>(
        string name,
        Func<NodeContext<TOut>, Task<NodeOutput<TOut>>> compute,
        IReadOnlyDictionary<string, Port>? inputs = null,
        string? provenance = Relations.DerivedFrom,
        int priority = 0,
        Scope? scope = null,
        IReadOnlyList<Expectation>? expectations = null,
        ExpectationAction onExpectationViolation = ExpectationAction.Block)
    {
        ArgumentNullException.ThrowIfNull(compute);
        return RegisterNode<TOut>(name, inputs, provenance, priority, null, scope,
            async ctx => (NodeOutput)await compute(new NodeContext<TOut>(ctx)).ConfigureAwait(false),
            expectations, onExpectationViolation);
    }

    /// <summary>
    /// Registers a node from a decorated/bindable method delegate. Parameters
    /// are injected automatically: Flow inputs by name (payload or
    /// <c>Artifact&lt;T&gt;</c>), <see cref="Progress"/>, <see cref="Outbox"/>,
    /// <see cref="Human{TOut}"/>, <see cref="NodeContext"/>, services,
    /// <see cref="CancellationToken"/>, and more. Return types <c>TOut</c>,
    /// <see cref="NodeOutput{TOut}"/> and their <c>Task</c>/<c>ValueTask</c>
    /// variants are accepted.
    /// </summary>
    public NodeHandle<TOut> Node<TOut>(
        string name,
        Delegate compute,
        IReadOnlyDictionary<string, Port>? inputs = null,
        string? provenance = Relations.DerivedFrom,
        int priority = 0,
        Scope? scope = null,
        IReadOnlyList<Expectation>? expectations = null,
        ExpectationAction onExpectationViolation = ExpectationAction.Block)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(compute);
        if (!NodeMethodRegistry.TryCreateBinder<TOut>(compute, inputs, name, out var bound))
        {
            bound = NodeMethodBinder.Bind<TOut>(name, compute, inputs);
        }
        return Node<TOut>(name, bound!, inputs, provenance, priority, scope, expectations, onExpectationViolation);
    }

    /// <summary>
    /// Registers a bindable node method without an explicit name; the node
    /// name defaults to the method name. Pass <paramref name="name"/> to
    /// override it (for example <c>"reply"</c>).
    /// </summary>
    public NodeHandle<TOut> Node<TOut>(
        Delegate compute,
        IReadOnlyDictionary<string, Port>? inputs = null,
        string? name = null,
        string? provenance = Relations.DerivedFrom,
        int priority = 0,
        Scope? scope = null,
        IReadOnlyList<Expectation>? expectations = null,
        ExpectationAction onExpectationViolation = ExpectationAction.Block)
    {
        ArgumentNullException.ThrowIfNull(compute);
        return Node<TOut>(
            name ?? compute.Method.Name,
            compute,
            inputs,
            provenance,
            priority,
            scope,
            expectations,
            onExpectationViolation);
    }

    // ------------------------------------------------------------- stages

    /// <summary>Declares an ordered execution stage. Staged and flat nodes cannot be mixed.</summary>
    /// <param name="name">Unique stage name inside the flow.</param>
    /// <param name="reopen">Allow later events to re-enter this stage.</param>
    /// <param name="wake">How the stage wakes on artifacts that already exist when it starts.</param>
    public FlowStage Stage(string name, bool reopen = false, StageWake wake = StageWake.Turn)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (_stages.Any(s => s.Name == name))
        {
            throw new ArgumentException($"duplicate stage name '{name}'", nameof(name));
        }
        var stage = new FlowStage(this, name, reopen, wake);
        _stages.Add(stage);
        return stage;
    }

    /// <summary>
    /// Fans in alternative ports of one payload type: a matching event on any
    /// of the ports wakes the node. Read the input with <c>Get&lt;T&gt;</c> or
    /// <c>GetAll&lt;T&gt;</c> like a regular binding.
    /// </summary>
    public Port<T> AnyOf<T>(params Port<T>[] ports)
    {
        ArgumentNullException.ThrowIfNull(ports);
        if (ports.Length < 2)
        {
            throw new ArgumentException("AnyOf needs at least two ports", nameof(ports));
        }
        var leaves = new List<Port>(ports.Length);
        foreach (var port in ports)
        {
            ArgumentNullException.ThrowIfNull(port);
            EnsureOwned(port, nameof(ports));
            leaves.Add(port);
        }
        return new Port<T>(new PortState
        {
            Flow = this,
            ArtifactType = typeof(T),
            ValueType = typeof(T),
            Event = PortEvent.Created,
            IsTrigger = true,
            AnyOfPorts = leaves,
        });
    }

    /// <summary>
    /// Fans in alternative ports of any payload types: a matching event on any
    /// of the ports wakes the node. Read the resolved artifact with
    /// <c>GetAny</c> or cast the result of <c>GetAllAny</c>.
    /// </summary>
    public Port<object> AnyOf(params Port[] ports)
    {
        ArgumentNullException.ThrowIfNull(ports);
        if (ports.Length < 2)
        {
            throw new ArgumentException("AnyOf needs at least two ports", nameof(ports));
        }
        var leaves = new List<Port>(ports.Length);
        foreach (var port in ports)
        {
            ArgumentNullException.ThrowIfNull(port);
            EnsureOwned(port, nameof(ports));
            leaves.Add(port);
        }
        return new Port<object>(new PortState
        {
            Flow = this,
            ArtifactType = typeof(object),
            ValueType = typeof(object),
            Event = PortEvent.Created,
            IsTrigger = true,
            AnyOfPorts = leaves,
        });
    }

    /// <summary>
    /// Correlates two trigger ports into one all-of join group. The node wakes
    /// once when artifacts for every joined port with the same key exist; bind
    /// both returned ports as node inputs.
    /// </summary>
    public (Port<T1> First, Port<T2> Second) Join<T1, T2>(
        Port<T1> first,
        Port<T2> second,
        Func<T1, string?> firstKey,
        Func<T2, string?> secondKey,
        bool debounce = true,
        JoinDuplicatePolicy? onDuplicate = null)
    {
        ValidateJoinPort(first, nameof(first));
        ValidateJoinPort(second, nameof(second));
        RejectDuplicateJoinTypes(first, second);
        ArgumentNullException.ThrowIfNull(firstKey);
        ArgumentNullException.ThrowIfNull(secondKey);
        var group = new JoinGroup(_nextJoinId++, debounce, onDuplicate);
        var taggedFirst = TagJoin(first, group, new JoinMember(data => firstKey((T1)data)), debounce);
        var taggedSecond = TagJoin(second, group, new JoinMember(data => secondKey((T2)data)), debounce);
        return (taggedFirst, taggedSecond);
    }

    /// <summary>
    /// Correlates three trigger ports into one all-of join group. The node
    /// wakes once when artifacts for every joined port with the same key exist.
    /// </summary>
    public (Port<T1> First, Port<T2> Second, Port<T3> Third) Join<T1, T2, T3>(
        Port<T1> first,
        Port<T2> second,
        Port<T3> third,
        Func<T1, string?> firstKey,
        Func<T2, string?> secondKey,
        Func<T3, string?> thirdKey,
        bool debounce = true,
        JoinDuplicatePolicy? onDuplicate = null)
    {
        ValidateJoinPort(first, nameof(first));
        ValidateJoinPort(second, nameof(second));
        ValidateJoinPort(third, nameof(third));
        RejectDuplicateJoinTypes(first, second, third);
        ArgumentNullException.ThrowIfNull(firstKey);
        ArgumentNullException.ThrowIfNull(secondKey);
        ArgumentNullException.ThrowIfNull(thirdKey);
        var group = new JoinGroup(_nextJoinId++, debounce, onDuplicate);
        var taggedFirst = TagJoin(first, group, new JoinMember(data => firstKey((T1)data)), debounce);
        var taggedSecond = TagJoin(second, group, new JoinMember(data => secondKey((T2)data)), debounce);
        var taggedThird = TagJoin(third, group, new JoinMember(data => thirdKey((T3)data)), debounce);
        return (taggedFirst, taggedSecond, taggedThird);
    }

    // ------------------------------------------------------------ outputs

    /// <summary>Marks a port as an output of the flow.</summary>
    public Flow Output(Port port)
    {
        ArgumentNullException.ThrowIfNull(port);
        if (!ReferenceEquals(port.State.Flow, this))
        {
            throw new ArgumentException("output port belongs to another flow", nameof(port));
        }
        _outputs.Add(port);
        return this;
    }

    /// <summary>Marks the primary created port of a node as an output.</summary>
    public Flow Output<TOut>(NodeHandle<TOut> handle)
    {
        ArgumentNullException.ThrowIfNull(handle);
        return Output(handle.Created);
    }

    // ------------------------------------------------------ compilation

    /// <summary>Returns validation errors of the current definition without throwing.</summary>
    public IReadOnlyList<string> Validate() => new CompiledFlow(this).Validate();

    /// <summary>Returns non-fatal static validation warnings of the current definition.</summary>
    public IReadOnlyList<FlowValidationIssue> Warnings() => new CompiledFlow(this).Warnings();

    /// <summary>Validates the flow and returns an immutable compiled snapshot.</summary>
    /// <exception cref="FlowValidationException">The flow has static wiring errors.</exception>
    public CompiledFlow Compile()
    {
        var compiled = new CompiledFlow(this);
        var errors = compiled.Validate();
        if (errors.Count > 0)
        {
            throw new FlowValidationException(errors);
        }
        return compiled;
    }

    /// <summary>Validates and compiles the flow, then wraps it into a runnable application.</summary>
    public Application BuildApplication(RunConfig? config = null) =>
        Compile().CreateApplication(config);

    /// <summary>Derives the static wiring contract from the current definition.</summary>
    public WiringReport Wiring() => new CompiledFlow(this).Wiring();

    /// <summary>Serializes the static wiring contract as JSON.</summary>
    public string WiringJson() => new CompiledFlow(this).WiringJson();

    /// <summary>Renders a readable description of the compiled graph.</summary>
    public string Describe() => new CompiledFlow(this).Describe();

    /// <summary>Renders a Mermaid flowchart of the compiled graph.</summary>
    public string Mermaid() => new CompiledFlow(this).Mermaid();

    /// <summary>Returns the content-addressed manifest of this flow's node expectations.</summary>
    public ExpectationManifest ExpectationManifest() => new CompiledFlow(this).ExpectationManifest;

    // ---------------------------------------------------------- internal

    internal NodeHandle<TOut> RegisterNode<TOut>(
        string name,
        IReadOnlyDictionary<string, Port>? inputs,
        string? provenance,
        int priority,
        FlowStage? stage,
        Scope? scope,
        Func<NodeContext, Task<NodeOutput>> compute,
        IReadOnlyList<Expectation>? expectations = null,
        ExpectationAction onExpectationViolation = ExpectationAction.Block)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var bindings = new List<KeyValuePair<string, Port>>();
        if (inputs is not null)
        {
            foreach (var pair in inputs)
            {
                if (string.IsNullOrWhiteSpace(pair.Key))
                {
                    throw new ArgumentException("input binding name must be non-empty", nameof(inputs));
                }
                if (pair.Value is null)
                {
                    throw new ArgumentException($"input '{pair.Key}' has no source port", nameof(inputs));
                }
                if (!ReferenceEquals(pair.Value.State.Flow, this))
                {
                    throw new ArgumentException(
                        $"input '{pair.Key}' binds a port from another flow", nameof(inputs));
                }
                bindings.Add(pair);
            }
        }
        var spec = new NodeSpec
        {
            Flow = this,
            Name = name,
            OutputType = typeof(TOut),
            Compute = compute,
            Bindings = bindings,
            Provenance = provenance,
            Priority = priority,
            Scope = scope,
            Stage = stage,
            Expectations = expectations?.ToArray() ?? [],
            OnExpectationViolation = onExpectationViolation,
        };
        if (stage is null)
        {
            _nodes.Add(spec);
        }
        else
        {
            stage.Nodes.Add(spec);
        }
        return new NodeHandle<TOut>(spec);
    }

    private void EnsureOwned(Port port, string paramName)
    {
        if (!ReferenceEquals(port.State.Flow, this))
        {
            throw new ArgumentException("port belongs to another flow", paramName);
        }
    }

    private void ValidateJoinPort(Port port, string paramName)
    {
        ArgumentNullException.ThrowIfNull(port, paramName);
        EnsureOwned(port, paramName);
        if (port.State.Join is not null)
        {
            throw new ArgumentException("port is already part of a join group", paramName);
        }
    }

    private void RejectDuplicateJoinTypes(params Port[] ports)
    {
        var seen = new Dictionary<Type, Port>();
        foreach (var port in ports)
        {
            var type = port.State.ArtifactType;
            if (seen.ContainsKey(type))
            {
                throw new ArgumentException(
                    $"Flow '{Name}': flow.join groups artifact type '{type.Name}' more than once; " +
                    "a type-keyed join cannot distinguish two same-type ports. " +
                    "Use distinct wrapper models or a predicate instead.",
                    nameof(ports));
            }
            seen[type] = port;
        }
    }

    private Port<T> TagJoin<T>(Port<T> source, JoinGroup group, JoinMember member, bool debounce)
    {
        var tagged = new Port<T>(source.State with
        {
            Join = group,
            JoinMember = member,
            IsDebounced = source.IsDebounced || debounce,
        });
        member.Port = tagged;
        group.Members.Add(member);
        return tagged;
    }
}
