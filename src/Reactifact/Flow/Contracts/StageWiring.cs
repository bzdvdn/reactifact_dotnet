namespace Reactifact;

/// <summary>A stage in the static wiring contract.</summary>
/// <param name="Name">Unique stage name.</param>
/// <param name="Wake">How the stage wakes on already existing artifacts.</param>
/// <param name="Reopen">True when later events may re-enter the stage.</param>
/// <param name="Nodes">Node names in registration order.</param>
public sealed record StageWiring(
    string Name,
    StageWake Wake,
    bool Reopen,
    IReadOnlyList<string> Nodes);
