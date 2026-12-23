namespace Reactifact;

/// <summary>Resource limits for one turn (run). No limits by default.</summary>
public sealed record Budget
{
    /// <summary>Maximum number of node executions in the turn.</summary>
    public int? MaxRuns { get; init; }

    /// <summary>Maximum number of generations in the turn.</summary>
    public int? MaxIterations { get; init; }

    /// <summary>Hard wall-clock deadline for the turn.</summary>
    public TimeSpan? MaxDuration { get; init; }
}
