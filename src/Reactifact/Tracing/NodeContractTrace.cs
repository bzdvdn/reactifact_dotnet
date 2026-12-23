namespace Reactifact;

/// <summary>Declared node contract captured on a trace span for the dashboard.</summary>
/// <param name="Consumes">Stable type ids of the declared input bindings.</param>
/// <param name="Produces">Stable type id of the declared output artifact.</param>
/// <param name="Tools">Declared tool names, when known.</param>
/// <param name="Priority">Scheduling priority of the node.</param>
public sealed record NodeContractTrace(
    IReadOnlyList<string> Consumes,
    string Produces,
    IReadOnlyList<string> Tools,
    int Priority);
