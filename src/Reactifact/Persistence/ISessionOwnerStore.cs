namespace Reactifact;

/// <summary>
/// Optional ownership contract for session stores. When a host supplies an
/// owner id (for example the authenticated principal id), <see cref="Chat"/>
/// rejects access from other owners and claims ownership on first save.
/// </summary>
public interface ISessionOwnerStore
{
    /// <summary>Returns the persisted owner id, or null when the session is unowned/absent.</summary>
    ValueTask<string?> GetOwnerAsync(string sessionId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Atomically claims an unowned session for <paramref name="ownerId"/>.
    /// Returns true when the session is now owned by that id; false when it is
    /// absent or owned by someone else.
    /// </summary>
    ValueTask<bool> TryClaimOwnerAsync(string sessionId, string ownerId, CancellationToken cancellationToken = default);

    /// <summary>Removes ownership metadata for a session (used when deleting it).</summary>
    ValueTask RemoveOwnerAsync(string sessionId, CancellationToken cancellationToken = default);
}
