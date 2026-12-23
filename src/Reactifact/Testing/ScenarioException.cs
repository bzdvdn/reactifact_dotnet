namespace Reactifact;

/// <summary>Thrown when a scenario cannot be extracted, loaded or resolved.</summary>
/// <param name="message">Human-readable failure message.</param>
public sealed class ScenarioException(string message) : Exception(message);
