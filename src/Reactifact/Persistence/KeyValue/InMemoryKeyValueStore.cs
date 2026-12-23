namespace Reactifact;

/// <summary>Thread-safe in-memory key/value backend.</summary>
public sealed class InMemoryKeyValueStore : IKeyValueStore
{
    private readonly object _gate = new();
    private readonly Dictionary<string, string> _values = new(StringComparer.Ordinal);

    /// <inheritdoc />
    public string? Get(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        lock (_gate)
        {
            return _values.TryGetValue(key, out var value) ? value : null;
        }
    }

    /// <inheritdoc />
    public void Set(string key, string value)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(value);
        lock (_gate)
        {
            _values[key] = value;
        }
    }

    /// <inheritdoc />
    public bool Delete(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        lock (_gate)
        {
            return _values.Remove(key);
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<string> Keys()
    {
        lock (_gate)
        {
            return _values.Keys.OrderBy(key => key, StringComparer.Ordinal).ToArray();
        }
    }
}
