namespace Reactifact;

/// <summary>Strongly typed handle over the primary artifact a node produces.</summary>
/// <typeparam name="TOut">Artifact payload type produced by the node.</typeparam>
public sealed class NodeHandle<TOut> : NodeHandle
{
    internal NodeHandle(NodeSpec spec) : base(spec)
    {
    }

    internal new NodeSpec Spec => base.Spec;

    internal Port<TOut> CreatedPort => new(Spec.PrimaryPortState());

    /// <summary>Port that wakes on artifacts created by this node.</summary>
    public Port<TOut> Created => CreatedPort;

    /// <summary>Port that wakes on updates of artifacts produced by this node.</summary>
    public Port<TOut> Updated => CreatedPort.Updated();

    /// <summary>Port that wakes on creation and updates of this node's artifacts.</summary>
    public Port<TOut> Changed => CreatedPort.Changed();

    /// <summary>Port that wakes on deletion of this node's artifacts.</summary>
    public Port<TOut> Deleted => CreatedPort.Deleted();

    /// <summary>Creates port for this node's output without using it as a wake trigger.</summary>
    public Port<TOut> Readonly() => CreatedPort.Readonly();

    internal override Port PrimaryPort => CreatedPort;

    /// <summary>Implicitly uses the node's created port when binding inputs.</summary>
    public static implicit operator Port<TOut>(NodeHandle<TOut> handle) => handle.Created;
}
