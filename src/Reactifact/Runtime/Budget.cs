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

    /// <summary>
    /// Maximum total LLM tokens (prompt + completion) over the turn. A model
    /// call may finish; the next generation/loop step observes the limit.
    /// </summary>
    public int? MaxTokens { get; init; }

    /// <summary>
    /// Maximum total LLM cost over the turn, computed through
    /// <see cref="RuntimeResources.Pricer"/>. Inert (with a warning) when no
    /// pricer is configured.
    /// </summary>
    public double? MaxCost { get; init; }
}
