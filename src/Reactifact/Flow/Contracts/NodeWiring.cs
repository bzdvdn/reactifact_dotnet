namespace Reactifact;

/// <summary>A node in the static wiring contract.</summary>
/// <param name="Name">Unique node name.</param>
/// <param name="Produces">Stable type id of the declared output artifact.</param>
/// <param name="Stage">Stage name, or null for a flat node.</param>
/// <param name="Priority">Scheduling and commit priority (lower runs first).</param>
/// <param name="Provenance">Default provenance relation, or null when disabled.</param>
/// <param name="Inputs">Input bindings in declaration order.</param>
/// <param name="Scope">Correlation scope field applied to the node inputs, or null.</param>
public sealed record NodeWiring(
    string Name,
    string Produces,
    string? Stage,
    int Priority,
    string? Provenance,
    IReadOnlyList<BindingWiring> Inputs,
    string? Scope = null);
