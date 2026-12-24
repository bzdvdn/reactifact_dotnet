namespace Reactifact;

/// <summary>
/// Optional optimistic-concurrency extension for session stores. Stores that
/// implement it let <see cref="Chat"/> detect writes from other processes or
/// instances instead of silently overwriting newer state.
/// </summary>
public interface IConcurrentSessionStore : ISessionStore
{
    /// <summary>
    /// Loads a session together with its opaque revision. Returns null and
    /// <paramref name="revision"/> 0 when the session does not exist.
    /// </summary>
    Context? LoadVersioned(string sessionId, out long revision);

    /// <summary>
    /// Saves only when the persisted revision still equals
    /// <paramref name="expectedRevision"/> (or the session is still absent when
    /// the expectation is null). Writes the new revision on success.
    /// </summary>
    bool TrySave(string sessionId, Context context, long? expectedRevision, out long revision);
}
