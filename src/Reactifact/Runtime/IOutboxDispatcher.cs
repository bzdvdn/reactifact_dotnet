namespace Reactifact;

/// <summary>
/// Performs one committed <see cref="PendingAction"/>. The runtime marks the
/// action dispatched after a successful call and failed (then rethrows) when
/// the dispatcher throws. Implementations must be idempotent on
/// <see cref="PendingAction.IdempotencyKey"/>.
/// </summary>
public interface IOutboxDispatcher
{
    /// <summary>Dispatches one committed outbox action.</summary>
    ValueTask DispatchAsync(Artifact<PendingAction> action, CancellationToken cancellationToken);
}
