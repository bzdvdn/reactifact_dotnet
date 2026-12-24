namespace Reactifact;

/// <summary>Cross-turn limits for one quota key over a rolling window (null means unlimited).</summary>
public sealed record Quota
{
    /// <summary>Maximum total tokens (prompt + completion) in the window.</summary>
    public long? MaxTokens { get; init; }
    /// <summary>Maximum accumulated cost in the window.</summary>
    public double? MaxCost { get; init; }
    /// <summary>Maximum number of LLM calls in the window.</summary>
    public int? MaxCalls { get; init; }
    /// <summary>Window length; null means the quota is lifetime/long-lived.</summary>
    public TimeSpan? Window { get; init; }
}
