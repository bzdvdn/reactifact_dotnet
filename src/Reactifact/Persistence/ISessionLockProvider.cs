namespace Reactifact;

/// <summary>
/// Optional cross-process/cross-instance mutual exclusion for a chat session
/// turn. <see cref="Chat"/> acquires the lock around session reads, writes
/// and deletion so multi-instance deployments serialize a session instead of
/// racing optimistic revisions.
/// </summary>
public interface ISessionLockProvider
{
    /// <summary>Acquires an exclusive lease for <paramref name="sessionId"/>.</summary>
    ValueTask<IAsyncDisposable> AcquireLockAsync(string sessionId, CancellationToken cancellationToken = default);
}
