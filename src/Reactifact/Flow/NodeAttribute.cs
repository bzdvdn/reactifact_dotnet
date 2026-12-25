namespace Reactifact;

/// <summary>
/// Marks a method as a node step that may be bound by
/// <see cref="Flow.Node{TOut}(string, Delegate, IReadOnlyDictionary{string, Port}?, string?, int, Scope?, IReadOnlyList{Expectation}?, ExpectationAction)"/>
/// with automatic injection of inputs, progress, HITL/outbox collaborators,
/// services and cancellation tokens.
/// </summary>
[AttributeUsage(AttributeTargets.Method, Inherited = false)]
public sealed class NodeAttribute : Attribute
{
}
