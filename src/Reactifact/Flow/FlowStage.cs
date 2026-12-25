namespace Reactifact;

/// <summary>A stage builder: nodes registered here run after earlier stages settle.</summary>
public sealed class FlowStage
{
    internal FlowStage(Flow flow, string name, bool reopen, StageWake wake)
    {
        Flow = flow;
        Name = name;
        Reopen = reopen;
        Wake = wake;
    }

    /// <summary>The flow that owns the stage.</summary>
    public Flow Flow { get; }

    /// <summary>The unique stage name inside the flow.</summary>
    public string Name { get; }

    /// <summary>True when later events may re-enter this stage.</summary>
    public bool Reopen { get; }

    /// <summary>How the stage wakes on artifacts that already exist when it starts.</summary>
    public StageWake Wake { get; }

    internal List<NodeSpec> Nodes { get; } = [];

    /// <summary>Registers a synchronous node in this stage.</summary>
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
        return Flow.RegisterNode<TOut>(name, inputs, provenance, priority, this, scope,
            ctx => Task.FromResult((NodeOutput)compute(new NodeContext<TOut>(ctx))),
            expectations, onExpectationViolation);
    }

    /// <summary>Registers an asynchronous node in this stage; may return a typed or base <see cref="NodeOutput"/>.</summary>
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
        return Flow.RegisterNode<TOut>(name, inputs, provenance, priority, this, scope,
            async ctx => (NodeOutput)await compute(new NodeContext<TOut>(ctx)).ConfigureAwait(false),
            expectations, onExpectationViolation);
    }

    /// <summary>Registers a bindable node method in this stage with automatic parameter injection.</summary>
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

    /// <summary>Registers a bindable node method without an explicit name; defaults to the method name.</summary>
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
        return Node<TOut>(name ?? compute.Method.Name, compute, inputs, provenance, priority, scope,
            expectations, onExpectationViolation);
    }
}
