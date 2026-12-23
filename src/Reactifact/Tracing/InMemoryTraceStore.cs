namespace Reactifact;

/// <summary>Thread-safe in-memory trace store, useful for tests and local dashboards.</summary>
public sealed class InMemoryTraceStore : ITraceStore
{
    private readonly object _gate = new();
    private readonly List<RunTrace> _traces = [];

    /// <inheritdoc />
    public void Save(RunTrace trace)
    {
        ArgumentNullException.ThrowIfNull(trace);
        lock (_gate)
        {
            _traces.Add(trace);
        }
    }

    /// <inheritdoc />
    public RunTrace? Latest()
    {
        lock (_gate)
        {
            return _traces.Count == 0 ? null : _traces[^1];
        }
    }

    /// <inheritdoc />
    public RunTrace? Get(string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        lock (_gate)
        {
            return _traces.LastOrDefault(trace => trace.Id == id);
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<RunTrace> List()
    {
        lock (_gate)
        {
            return _traces.ToArray();
        }
    }

    /// <inheritdoc />
    public void Clear()
    {
        lock (_gate)
        {
            _traces.Clear();
        }
    }
}
