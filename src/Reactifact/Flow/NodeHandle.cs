namespace Reactifact;

/// <summary>Non-generic handle to a registered flow node.</summary>
public abstract class NodeHandle
{
    internal NodeHandle(NodeSpec spec) => Spec = spec;

    internal NodeSpec Spec { get; }

    /// <summary>The flow that owns the node.</summary>
    public Flow Flow => Spec.Flow;

    /// <summary>The unique node name inside the flow.</summary>
    public string Name => Spec.Name;

    internal abstract Port PrimaryPort { get; }
}
