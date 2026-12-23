namespace Reactifact;

/// <summary>A flow input in the static wiring contract.</summary>
/// <param name="Type">Stable type id of the input artifact.</param>
/// <param name="Name">Optional human-readable input name.</param>
public sealed record InputWiring(string Type, string? Name);
