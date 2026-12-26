namespace Reactifact;

/// <summary>Retry and exponential-backoff policy for outbox dispatch attempts.</summary>
public sealed record OutboxRetryPolicy
{
    /// <summary>Maximum dispatch attempts per action, including the first one (default 1).</summary>
    public int MaxAttempts { get; init; } = 1;

    /// <summary>Delay before the first retry (default zero).</summary>
    public TimeSpan InitialDelay { get; init; } = TimeSpan.Zero;

    /// <summary>Exponential multiplier applied to the delay after each failed attempt (default 2).</summary>
    public double BackoffMultiplier { get; init; } = 2.0;

    /// <summary>Validates the retry policy configuration.</summary>
    public void Validate()
    {
        if (MaxAttempts < 1)
        {
            throw new InvalidOperationException("MaxAttempts must be at least 1");
        }
        if (InitialDelay < TimeSpan.Zero || double.IsNaN(BackoffMultiplier) || double.IsInfinity(BackoffMultiplier) || BackoffMultiplier < 0)
        {
            throw new InvalidOperationException("invalid backoff configuration");
        }
    }

    /// <summary>Computes the delay before retrying after the given failed attempt number (1-based).</summary>
    public TimeSpan DelayBeforeRetry(int failedAttempt)
    {
        if (failedAttempt < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(failedAttempt), "failedAttempt must be at least 1");
        }
        Validate();
        if (InitialDelay == TimeSpan.Zero || BackoffMultiplier == 0)
        {
            return TimeSpan.Zero;
        }
        var milliseconds = InitialDelay.TotalMilliseconds * Math.Pow(BackoffMultiplier, failedAttempt - 1);
        return TimeSpan.FromMilliseconds(milliseconds);
    }
}
