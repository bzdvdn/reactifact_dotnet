namespace Reactifact;

/// <summary>A flow output in the static wiring contract.</summary>
/// <param name="Type">Stable type id of the output artifact.</param>
/// <param name="SourceNode">Node that produces the output, or null for an input passthrough.</param>
public sealed record OutputWiring(string Type, string? SourceNode);
