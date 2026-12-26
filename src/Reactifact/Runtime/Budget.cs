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

    /// <summary>Validates limit values, throwing early for negative or non-finite limits.</summary>
    public void Validate()
    {
        if (MaxRuns is < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(MaxRuns), "MaxRuns must be >= 0");
        }
        if (MaxIterations is < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(MaxIterations), "MaxIterations must be >= 0");
        }
        if (MaxTokens is < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(MaxTokens), "MaxTokens must be >= 0");
        }
        if (MaxDuration is { } duration && duration < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(MaxDuration), "MaxDuration must be >= zero");
        }
        if (MaxCost is { } cost && (double.IsNaN(cost) || double.IsInfinity(cost) || cost < 0))
        {
            throw new ArgumentOutOfRangeException(nameof(MaxCost), "MaxCost must be finite and >= 0");
        }
    }
}
