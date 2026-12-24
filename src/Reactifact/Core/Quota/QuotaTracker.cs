namespace Reactifact;

/// <summary>Checks and records cross-turn usage against a <see cref="Quota"/> keyed by principal/tenant.</summary>
public sealed class QuotaTracker
{
    private readonly object _gate = new();
    private readonly Func<DateTimeOffset> _clock;
    private IQuotaStore _store;

    /// <summary>Creates a quota tracker.</summary>
    /// <param name="quota">Limits to enforce.</param>
    /// <param name="store">Optional shared window store (default in-memory).</param>
    /// <param name="clock">Optional clock for window rollover (defaults to UTC now).</param>
    public QuotaTracker(Quota quota, IQuotaStore? store = null, Func<DateTimeOffset>? clock = null)
    {
        ArgumentNullException.ThrowIfNull(quota);
        if (quota.MaxTokens is < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(quota), "MaxTokens must be non-negative");
        }
        if (quota.MaxCost is { } maxCost && (maxCost < 0 || double.IsNaN(maxCost) || double.IsInfinity(maxCost)))
        {
            throw new ArgumentOutOfRangeException(nameof(quota), "MaxCost must be finite and non-negative");
        }
        if (quota.MaxCalls is < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(quota), "MaxCalls must be non-negative");
        }
        if (quota.Window is { } window && window <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(quota), "Window must be positive");
        }
        Quota = quota;
        _store = store ?? new InMemoryQuotaStore();
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    /// <summary>Configured limits.</summary>
    public Quota Quota { get; }

    /// <summary>Store backing quota windows.</summary>
    public IQuotaStore Store => _store;

    /// <summary>Returns the active window, resetting it when the configured window elapsed.</summary>
    private QuotaWindow WindowFor(string key)
    {
        var now = _clock();
        var window = _store.Get(key);
        if (window is null ||
            (Quota.Window is { } duration && now - window.StartedAt >= duration))
        {
            window = new QuotaWindow(now, new QuotaUsage());
            _store.Set(key, window);
        }
        return window;
    }

    /// <summary>Current usage for a key in its active window.</summary>
    public QuotaUsage Usage(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        lock (_gate)
        {
            return WindowFor(key).Usage;
        }
    }

    /// <summary>Returns the exceeded limit, or null while the key is within quota.</summary>
    public QuotaExceededException? Exceeded(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        lock (_gate)
        {
            var usage = WindowFor(key).Usage;
            if (Quota.MaxTokens is { } maxTokens && usage.Tokens >= maxTokens)
            {
                return new QuotaExceededException(key, "max_tokens", usage);
            }
            if (Quota.MaxCost is { } maxCost && usage.Cost >= maxCost)
            {
                return new QuotaExceededException(key, "max_cost", usage);
            }
            if (Quota.MaxCalls is { } maxCalls && usage.Calls >= maxCalls)
            {
                return new QuotaExceededException(key, "max_calls", usage);
            }
            return null;
        }
    }

    /// <summary>Throws <see cref="QuotaExceededException"/> when the key is over quota.</summary>
    public void EnsureWithinQuota(string key)
    {
        if (Exceeded(key) is { } exceeded)
        {
            throw exceeded;
        }
    }

    /// <summary>Records consumption for a key in its current window.</summary>
    public void Record(string key, long tokens = 0, double cost = 0.0, int calls = 0)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        if (tokens < 0 || calls < 0 || double.IsNaN(cost) || double.IsInfinity(cost) || cost < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(tokens), "usage increments must be finite and non-negative");
        }
        lock (_gate)
        {
            var window = WindowFor(key);
            var usage = window.Usage with
            {
                Tokens = window.Usage.Tokens + tokens,
                Cost = window.Usage.Cost + cost,
                Calls = window.Usage.Calls + calls,
            };
            _store.Set(key, window with { Usage = usage });
        }
    }

    /// <summary>Clears one key's window when given, or all windows when null.</summary>
    public void Reset(string? key = null)
    {
        lock (_gate)
        {
            if (key is null)
            {
                _store = _store.GetType().GetConstructor(Type.EmptyTypes)?.Invoke(null) as IQuotaStore ?? new InMemoryQuotaStore();
                return;
            }
            _store.Set(key, new QuotaWindow(_clock(), new QuotaUsage()));
        }
    }
}
