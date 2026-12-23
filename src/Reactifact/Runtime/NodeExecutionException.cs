namespace Reactifact;

/// <summary>Wraps an exception thrown by a flow node, preserving the node name and inner exception.</summary>
/// <param name="nodeName">Name of the node that failed.</param>
/// <param name="innerException">The original exception thrown by the node.</param>
public sealed class NodeExecutionException(string nodeName, Exception innerException)
    : Exception($"node '{nodeName}' failed: {innerException.Message}", innerException)
{
    /// <summary>Name of the node that failed.</summary>
    public string NodeName { get; } = nodeName;
}
