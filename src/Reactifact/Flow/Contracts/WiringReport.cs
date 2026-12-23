namespace Reactifact;

/// <summary>Static wiring contract derived from the compiled flow graph.</summary>
/// <param name="Flow">Flow name.</param>
/// <param name="Inputs">Declared flow inputs.</param>
/// <param name="Outputs">Declared flow outputs.</param>
/// <param name="Nodes">Registered nodes with their bindings.</param>
/// <param name="Stages">Declared stages, empty for flat flows.</param>
/// <param name="Edges">Wake edges from inputs or producing nodes to target bindings.</param>
public sealed record WiringReport(
    string Flow,
    IReadOnlyList<InputWiring> Inputs,
    IReadOnlyList<OutputWiring> Outputs,
    IReadOnlyList<NodeWiring> Nodes,
    IReadOnlyList<StageWiring> Stages,
    IReadOnlyList<EdgeWiring> Edges);
