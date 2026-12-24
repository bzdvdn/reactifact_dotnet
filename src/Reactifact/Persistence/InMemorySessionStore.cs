namespace Reactifact;

/// <summary>Thread-safe in-memory session store; saves serialized snapshots, not live references.</summary>
public sealed class InMemorySessionStore : IAsyncConcurrentSessionStore, ISessionOwnerStore
{
    private readonly object _gate = new();
    private readonly Dictionary<string, StoredSession> _sessions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _owners = new(StringComparer.Ordinal);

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
            _owners.Remove(sessionId);
            return _sessions.Remove(sessionId);
        }
    }

    /// <inheritdoc />
    public ValueTask<string?> GetOwnerAsync(string sessionId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        lock (_gate)
        {
            return ValueTask.FromResult(_owners.TryGetValue(sessionId, out var owner) ? owner : null);
        }
    }

    /// <inheritdoc />
    public ValueTask<bool> TryClaimOwnerAsync(string sessionId, string ownerId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerId);
        lock (_gate)
        {
            if (!_sessions.ContainsKey(sessionId))
            {
                return ValueTask.FromResult(false);
            }
            if (_owners.TryGetValue(sessionId, out var existing))
            {
                return ValueTask.FromResult(string.Equals(existing, ownerId, StringComparison.Ordinal));
            }
            _owners[sessionId] = ownerId;
            return ValueTask.FromResult(true);
        }
    }

    /// <inheritdoc />
    public ValueTask RemoveOwnerAsync(string sessionId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        lock (_gate)
        {
            _owners.Remove(sessionId);
        }
        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public IReadOnlyList<string> List()
    {
        lock (_gate)
        {
            return _sessions.Keys.OrderBy(id => id, StringComparer.Ordinal).ToArray();
        }
    }


    /// <inheritdoc />
    public ValueTask<Context?> LoadAsync(string sessionId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(Load(sessionId));
    }

    /// <inheritdoc />
    public ValueTask SaveAsync(string sessionId, Context context, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Save(sessionId, context);
        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public ValueTask<bool> DeleteAsync(string sessionId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(Delete(sessionId));
    }

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<string>> ListAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(List());
    }

    /// <inheritdoc />
    public ValueTask<(Context? Context, long Revision)> LoadVersionedAsync(
        string sessionId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var context = LoadVersioned(sessionId, out var revision);
        return ValueTask.FromResult((context, revision));
    }

    /// <inheritdoc />
    public ValueTask<(bool Saved, long Revision)> TrySaveAsync(
        string sessionId,
        Context context,
        long? expectedRevision,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var saved = TrySave(sessionId, context, expectedRevision, out var revision);
        return ValueTask.FromResult((saved, revision));
    }

    private sealed record StoredSession(string Json, long Revision);
}
