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

    // -------------------------------------------------------------- nodes

    /// <summary>Registers a synchronous node. The lambda may return <typeparamref name="TOut"/> directly.</summary>
    /// <param name="name">Unique node name inside the flow.</param>
    /// <param name="compute">Node body receiving resolved inputs.</param>
    /// <param name="inputs">Input bindings from name to source port.</param>
    /// <param name="provenance">Default relation from triggering inputs to produced artifacts; null disables it.</param>
    /// <param name="priority">Lower values run and commit first within a generation.</param>
    public NodeHandle<TOut> Node<TOut>(
        string name,
        Func<NodeContext, NodeOutput<TOut>> compute,
        IReadOnlyDictionary<string, Port>? inputs = null,
        string? provenance = Relations.DerivedFrom,
        int priority = 0)
    {
        ArgumentNullException.ThrowIfNull(compute);
        return RegisterNode<TOut>(name, inputs, provenance, priority, null,
            ctx => Task.FromResult((NodeOutput)compute(ctx)));
    }

    /// <summary>Registers an asynchronous node returning a typed output.</summary>
    /// <param name="name">Unique node name inside the flow.</param>
    /// <param name="compute">Asynchronous node body receiving resolved inputs.</param>
    /// <param name="inputs">Input bindings from name to source port.</param>
    /// <param name="provenance">Default relation from triggering inputs to produced artifacts; null disables it.</param>
    /// <param name="priority">Lower values run and commit first within a generation.</param>
    public NodeHandle<TOut> Node<TOut>(
        string name,
        Func<NodeContext, Task<NodeOutput<TOut>>> compute,
        IReadOnlyDictionary<string, Port>? inputs = null,
        string? provenance = Relations.DerivedFrom,
        int priority = 0)
    {
        ArgumentNullException.ThrowIfNull(compute);
        return RegisterNode<TOut>(name, inputs, provenance, priority, null,
            async ctx => (NodeOutput)await compute(ctx).ConfigureAwait(false));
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

    // ---------------------------------------------------------- internal

    internal NodeHandle<TOut> RegisterNode<TOut>(
        string name,
        IReadOnlyDictionary<string, Port>? inputs,
        string? provenance,
        int priority,
        FlowStage? stage,
        Func<NodeContext, Task<NodeOutput>> compute)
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
            Stage = stage,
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
}
