namespace Reactifact;

/// <summary>In-process content-addressed capture archive for tests and local runs.</summary>
public sealed class InMemoryCaptureStore : ICaptureStore
{
    private readonly object _gate = new();
    private readonly Dictionary<string, byte[]> _items = new(StringComparer.Ordinal);

    /// <summary>Creates an empty in-memory capture store.</summary>
    public InMemoryCaptureStore()
    {
    }

    /// <summary>Number of distinct archived digests.</summary>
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
    public ValueTask<string> PutAsync(byte[] raw, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(raw);
        cancellationToken.ThrowIfCancellationRequested();
        var digest = Capture.RawDigest(raw);
        lock (_gate)
        {
            if (!_items.ContainsKey(digest))
            {
                _items[digest] = raw.ToArray();
            }
        }
        return ValueTask.FromResult(digest);
    }

    /// <inheritdoc />
    public ValueTask<byte[]?> GetAsync(string digest, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(digest);
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            return ValueTask.FromResult(_items.TryGetValue(digest, out var raw) ? raw.ToArray() : null);
        }
    }
}
