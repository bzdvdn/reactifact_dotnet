using System.Collections.Concurrent;

namespace Reactifact;

/// <summary>Process-local quota window store (use a shared store for multi-worker deployments).</summary>
public sealed class InMemoryQuotaStore : IQuotaStore
{
    private readonly ConcurrentDictionary<string, QuotaWindow> _windows = new(StringComparer.Ordinal);

    /// <inheritdoc />
    public QuotaWindow? Get(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        return _windows.TryGetValue(key, out var window) ? window : null;
    }

    /// <inheritdoc />
    public void Set(string key, QuotaWindow window)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(window);
        _windows[key] = window;
    }
}
