namespace Reactifact;

/// <summary>
/// Factory that turns a node method delegate plus input bindings into a
/// generated node compute delegate. Emitted source generators register
/// factories through <see cref="NodeMethodRegistry"/>.
/// </summary>
/// <param name="compute">The method-group delegate passed to <c>flow.Node</c>.</param>
/// <param name="inputs">Node input bindings, when provided.</param>
/// <param name="nodeName">Node name used in diagnostics.</param>
public delegate Delegate NodeBinderFactory(
    Delegate compute,
    IReadOnlyDictionary<string, Port>? inputs,
    string nodeName);
