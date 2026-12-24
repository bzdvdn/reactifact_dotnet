namespace Reactifact;

/// <summary>Consumption recorded for one quota key in its current window.</summary>
public sealed record QuotaUsage
{
    /// <summary>Total tokens (prompt + completion).</summary>
    public long Tokens { get; init; }
    /// <summary>Accumulated cost computed by the configured <see cref="Pricer"/>.</summary>
    public double Cost { get; init; }
    /// <summary>Number of LLM calls recorded.</summary>
    public int Calls { get; init; }
}
