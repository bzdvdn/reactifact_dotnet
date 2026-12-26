namespace Reactifact.Hosting;

/// <summary>Configuration for the optional hosted outbox relay.</summary>
public sealed class ReactifactOutboxWorkerOptions
{
    /// <summary>Session store scanned for pending <see cref="PendingAction"/> artifacts. Falls back to a registered <see cref="ISessionStore"/>.</summary>
    public ISessionStore? Store { get; set; }

    /// <summary>Delay between session-store scans (default 5 seconds).</summary>
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>Maximum concurrent sessions processed per poll (default 2).</summary>
    public int MaxConcurrentSessions { get; set; } = 2;

    /// <summary>Maximum time spent loading, flushing and saving one session (default 30 seconds).</summary>
    public TimeSpan SessionTimeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>Validates worker settings.</summary>
    public void Validate()
    {
        if (PollInterval <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(PollInterval), "PollInterval must be positive");
        }
        if (MaxConcurrentSessions < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(MaxConcurrentSessions), "MaxConcurrentSessions must be >= 1");
        }
        if (SessionTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(SessionTimeout), "SessionTimeout must be positive");
        }
    }
}
