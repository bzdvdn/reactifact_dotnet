namespace Reactifact;

/// <summary>Trace record of one generation: drained events and work outcome.</summary>
public sealed record GenerationTrace
{
    /// <summary>Generation number in the turn, starting at 1.</summary>
    public int Index { get; init; }

    /// <summary>Events that formed the generation batch.</summary>
    public IReadOnlyList<TraceEvent> Events { get; init; } = [];

    /// <summary>Number of work items scheduled against the snapshot.</summary>
    public int Scheduled { get; init; }

    /// <summary>Number of patches that produced a commit.</summary>
    public int Committed { get; init; }

    /// <summary>Wall-clock duration of the generation in milliseconds.</summary>
    public double DurationMs { get; init; }
}
