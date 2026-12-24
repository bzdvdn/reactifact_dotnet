namespace Reactifact;

/// <summary>
/// Async session persistence contract. Built-in stores implement this in
/// addition to the legacy synchronous <see cref="ISessionStore"/> so async
/// hosts and <see cref="Chat"/> avoid blocking threads on I/O.
/// </summary>
public interface IAsyncSessionStore : ISessionStore
{
    /// <summary>Loads a saved context, or null when the session does not exist.</summary>
    ValueTask<Context?> LoadAsync(string sessionId, CancellationToken cancellationToken = default);

    /// <summary>Saves the current context state under a session id, replacing any previous state.</summary>
    ValueTask SaveAsync(string sessionId, Context context, CancellationToken cancellationToken = default);

    /// <summary>Deletes a persisted session; returns true when it existed.</summary>
    ValueTask<bool> DeleteAsync(string sessionId, CancellationToken cancellationToken = default);

    /// <summary>Lists saved session ids in ordinal order.</summary>
    ValueTask<IReadOnlyList<string>> ListAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Async optimistic-concurrency extension for session stores. A store
/// implementing it lets <see cref="Chat"/> detect concurrent writers from
/// other requests or instances while using non-blocking I/O.
/// </summary>
public interface IAsyncConcurrentSessionStore : IAsyncSessionStore, IConcurrentSessionStore
{
    /// <summary>
    /// Loads a session together with its opaque revision. Returns null and
    /// revision 0 when the session does not exist.
    /// </summary>
    ValueTask<(Context? Context, long Revision)> LoadVersionedAsync(
        string sessionId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Saves only when the persisted revision still equals
    /// <paramref name="expectedRevision"/> (or the session is still absent when
    /// the expectation is null). Writes the new revision on success.
    /// </summary>
    ValueTask<(bool Saved, long Revision)> TrySaveAsync(
        string sessionId,
        Context context,
        long? expectedRevision,
        CancellationToken cancellationToken = default);
}
