namespace Reactifact;

/// <summary>
/// Async-flow-aware correlation fields attached to log records: run id,
/// session id, generation, agent/node and request id. Values flow across awaits
/// and are restored when the returned scope is disposed.
/// </summary>
public static class LogContext
{
    private static readonly AsyncLocal<Dictionary<string, object?>?> CurrentValue = new();

    /// <summary>Snapshot of the active correlation fields (empty outside a scope).</summary>
    public static IReadOnlyDictionary<string, object?> Current
    {
        get
        {
            var current = CurrentValue.Value;
            return current is null
                ? new Dictionary<string, object?>()
                : new Dictionary<string, object?>(current, StringComparer.Ordinal);
        }
    }

    /// <summary>Adds or replaces one correlation field for the duration of the returned scope.</summary>
    public static IDisposable Bind(string name, object? value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return Bind(new Dictionary<string, object?>(StringComparer.Ordinal) { [name] = value });
    }

    /// <summary>Adds or replaces several correlation fields for the duration of the returned scope.</summary>
    public static IDisposable Bind(IReadOnlyDictionary<string, object?> fields)
    {
        ArgumentNullException.ThrowIfNull(fields);
        var previous = CurrentValue.Value;
        var next = previous is null
            ? new Dictionary<string, object?>(StringComparer.Ordinal)
            : new Dictionary<string, object?>(previous, StringComparer.Ordinal);
        foreach (var pair in fields)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(pair.Key);
            if (pair.Value is null)
            {
                next.Remove(pair.Key);
            }
            else
            {
                next[pair.Key] = pair.Value;
            }
        }
        CurrentValue.Value = next;
        return new Scope(previous);
    }

    private sealed class Scope(Dictionary<string, object?>? previous) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            CurrentValue.Value = previous;
        }
    }
}
