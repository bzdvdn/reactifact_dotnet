namespace Reactifact;

/// <summary>Serializable summary of a runtime event captured in a trace.</summary>
/// <param name="Type">Kind of state change.</param>
/// <param name="ArtifactType">Stable type id of the affected payload.</param>
/// <param name="ArtifactId">Id of the affected artifact.</param>
public sealed record TraceEvent(EventType Type, string ArtifactType, string ArtifactId);
