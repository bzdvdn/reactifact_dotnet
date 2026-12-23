namespace Reactifact;

/// <summary>Thread-safe in-memory session store; saves serialized snapshots, not live references.</summary>
public sealed class InMemorySessionStore : ISessionStore
{
    private readonly object _gate = new();
    private readonly Dictionary<string, string> _sessions = new(StringComparer.Ordinal);

    /// <inheritdoc />
    public void Save(string sessionId, Context context)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        ArgumentNullException.ThrowIfNull(context);
        var json = ContextSerializer.ToJson(context);
        lock (_gate)
        {
            _sessions[sessionId] = json;
        }
    }

    /// <inheritdoc />
    public Context? Load(string sessionId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        string? json;
        lock (_gate)
        {
            _sessions.TryGetValue(sessionId, out json);
        }
        return json is null ? null : ContextSerializer.FromJson(json);
    }

    /// <inheritdoc />
    public bool Delete(string sessionId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        lock (_gate)
        {
            return _sessions.Remove(sessionId);
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<string> List()
    {
        lock (_gate)
        {
            return _sessions.Keys.OrderBy(id => id, StringComparer.Ordinal).ToArray();
        }
    }
}
