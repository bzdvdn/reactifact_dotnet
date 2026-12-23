namespace Reactifact;

/// <summary>How far a trace column searches for matching artifacts.</summary>
public enum TraceColumnScope
{
    /// <summary>Only the current run.</summary>
    Run,

    /// <summary>The current run's session up to and including the row.</summary>
    Session,

    /// <summary>A related HITL run (ask ↔ answer).</summary>
    RelatedRun,
}
