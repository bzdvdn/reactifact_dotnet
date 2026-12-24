namespace Reactifact;

/// <summary>Thread-safe in-memory session store; saves serialized snapshots, not live references.</summary>
public sealed class InMemorySessionStore : IConcurrentSessionStore
{
    private readonly object _gate = new();
    private readonly Dictionary<string, StoredSession> _sessions = new(StringComparer.Ordinal);

    /// <inheritdoc />
    public void Save(string sessionId, Context context)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        ArgumentNullException.ThrowIfNull(context);
        var json = ContextSerializer.ToJson(context);
        lock (_gate)
        {
            var revision = _sessions.TryGetValue(sessionId, out var existing) ? existing.Revision + 1 : 1;
            _sessions[sessionId] = new StoredSession(json, revision);
        }
    }

    /// <inheritdoc />
    public Context? Load(string sessionId) => LoadVersioned(sessionId, out _);

    /// <inheritdoc />
    public Context? LoadVersioned(string sessionId, out long revision)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        string? json;
        lock (_gate)
        {
            if (!_sessions.TryGetValue(sessionId, out var stored))
            {
                revision = 0;
                return null;
            }
            json = stored.Json;
            revision = stored.Revision;
        }
        return ContextSerializer.FromJson(json);
    }

    /// <inheritdoc />
    public bool TrySave(string sessionId, Context context, long? expectedRevision, out long revision)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        ArgumentNullException.ThrowIfNull(context);
        var json = ContextSerializer.ToJson(context);
        lock (_gate)
        {
            var exists = _sessions.TryGetValue(sessionId, out var existing);
            if (expectedRevision is null)
            {
                if (exists)
                {
                    revision = 0;
                    return false;
                }
                revision = 1;
                _sessions[sessionId] = new StoredSession(json, revision);
                return true;
            }
            if (!exists || existing!.Revision != expectedRevision.Value)
            {
                revision = 0;
                return false;
            }
            revision = existing.Revision + 1;
            _sessions[sessionId] = new StoredSession(json, revision);
            return true;
        }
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

    private sealed record StoredSession(string Json, long Revision);
}
