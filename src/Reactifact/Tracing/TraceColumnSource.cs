namespace Reactifact;

/// <summary>Where a trace column derives its value from.</summary>
public enum TraceColumnSource
{
    /// <summary>Artifact references in spans.</summary>
    Artifact,

    /// <summary>Session timeline projections (user/assistant/HITL).</summary>
    Timeline,
}
