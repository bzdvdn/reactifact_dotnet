namespace Reactifact.AI;

/// <summary>Thread-safe in-memory <see cref="IObservationStore"/>.</summary>
public sealed class InMemoryObservationStore : IObservationStore
{
    private readonly object _gate = new();
    private readonly Dictionary<string, ToolObservation> _items = new(StringComparer.Ordinal);

    /// <summary>Number of stored observations.</summary>
    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _items.Count;
            }
        }
    }

    /// <inheritdoc />
    public ValueTask<string> PutAsync(ToolObservation observation, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(observation);
        cancellationToken.ThrowIfCancellationRequested();
        var id = Guid.NewGuid().ToString("N");
        lock (_gate)
        {
            _items[id] = observation;
        }
        return ValueTask.FromResult(id);
    }

    /// <inheritdoc />
    public ValueTask<ToolObservation?> GetAsync(string observationId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(observationId);
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            return ValueTask.FromResult(_items.TryGetValue(observationId, out var observation) ? observation : null);
        }
    }

    /// <summary>Removes all stored observations.</summary>
    public void Clear()
    {
        lock (_gate)
        {
            _items.Clear();
        }
    }
}
