namespace Reactifact.AI;

/// <summary>State passed to a per-round tool selector.</summary>
/// <param name="Round">1-based loop round number.</param>
/// <param name="Query">Best-effort initial user prompt.</param>
/// <param name="Observations">Prior tool observations in call order.</param>
/// <param name="AvailableTools">Names of tools available before selection.</param>
public sealed record ToolSelectionContext(
    int Round,
    string Query,
    IReadOnlyList<ToolObservation> Observations,
    IReadOnlyList<string> AvailableTools);
