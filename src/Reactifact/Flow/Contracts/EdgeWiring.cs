namespace Reactifact;

/// <summary>A directed wake edge in the static wiring contract.</summary>
/// <param name="FromNode">Source node name, or null when the edge starts at a flow input.</param>
/// <param name="Type">Stable type id of the artifact carried by the edge.</param>
/// <param name="ToNode">Target node name.</param>
/// <param name="Binding">Target binding name.</param>
/// <param name="Event">Lifecycle event selected by the target port.</param>
public sealed record EdgeWiring(
    string? FromNode,
    string Type,
    string ToNode,
    string Binding,
    PortEvent Event);
