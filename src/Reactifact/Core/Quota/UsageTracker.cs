namespace Reactifact;

/// <summary>Accumulates prompt/completion tokens and computed cost for one runtime turn or provider wrapper.</summary>
public sealed class UsageTracker
{
    private readonly object _gate = new();

    /// <summary>Total prompt/input tokens.</summary>
    public long PromptTokens
    {
        get
        {
            lock (_gate)
            {
                return _promptTokens;
            }
        }
    }

    /// <summary>Total completion/output tokens.</summary>
    public long CompletionTokens
    {
        get
        {
            lock (_gate)
            {
                return _completionTokens;
            }
        }
    }

    /// <summary>Total prompt + completion tokens.</summary>
    public long TotalTokens => PromptTokens + CompletionTokens;

    /// <summary>Total accumulated cost.</summary>
    public double Cost
    {
        get
        {
            lock (_gate)
            {
                return _cost;
            }
        }
    }

    /// <summary>Number of accounted LLM calls.</summary>
    public int Calls
    {
        get
        {
            lock (_gate)
            {
                return _calls;
            }
        }
    }

    private long _promptTokens;
    private long _completionTokens;
    private int _calls;
    private double _cost;

    /// <summary>Records one call's token usage and cost.</summary>
    public void Record(long promptTokens, long completionTokens, double cost = 0.0, int calls = 0)
    {
        if (promptTokens < 0 || completionTokens < 0 || calls < 0 ||
            double.IsNaN(cost) || double.IsInfinity(cost) || cost < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(promptTokens), "usage increments must be finite and non-negative");
        }
        lock (_gate)
        {
            _promptTokens += promptTokens;
            _completionTokens += completionTokens;
            _calls += calls;
            _cost += cost;
        }
    }

    /// <summary>Clears accumulated counters.</summary>
    public void Reset()
    {
        lock (_gate)
        {
            _promptTokens = 0;
            _completionTokens = 0;
            _calls = 0;
            _cost = 0;
        }
    }
}
