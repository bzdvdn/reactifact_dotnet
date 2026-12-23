namespace Reactifact;

/// <summary>Typed node output over the artifact payload <typeparamref name="T"/>.</summary>
/// <typeparam name="T">Artifact payload type declared by the node.</typeparam>
public sealed class NodeOutput<T> : NodeOutput
{
    /// <summary>A no-op result for a node that declares <typeparamref name="T"/> as its output type.</summary>
    public static new NodeOutput<T> None { get; } = new() { Kind = NodeOutputKind.None };

    /// <summary>The typed payload of a create or update result.</summary>
    public T Value => (T)Payload!;

    /// <summary>Wraps a payload as a create/refresh result.</summary>
    public static implicit operator NodeOutput<T>(T data) => NodeOutput.Create(data);
}
