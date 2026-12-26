namespace Reactifact;

/// <summary>Session store capability adaptation with optimistic revision/CAS handling.</summary>
internal static class ChatSessionStoreAccess
{
    public static async ValueTask<(Context? Context, long Revision, bool Concurrent)> LoadAsync(
        ISessionStore store, string sessionId, CancellationToken cancellationToken)
    {
        switch (store)
        {
            case IAsyncConcurrentSessionStore asyncConcurrent:
                {
                    var (context, revision) = await asyncConcurrent
                        .LoadVersionedAsync(sessionId, cancellationToken).ConfigureAwait(false);
                    return (context, revision, true);
                }
            case IConcurrentSessionStore concurrent:
                {
                    var context = concurrent.LoadVersioned(sessionId, out var revision);
                    return (context, revision, true);
                }
            case IAsyncSessionStore asyncStore:
                {
                    var context = await asyncStore.LoadAsync(sessionId, cancellationToken).ConfigureAwait(false);
                    return (context, 0, false);
                }
            default:
                return (await Task.Run(() => store.Load(sessionId), cancellationToken).ConfigureAwait(false), 0, false);
        }
    }

    public static async ValueTask SaveAsync(
        ISessionStore store,
        string sessionId,
        Context context,
        (Context? Context, long Revision, bool Concurrent) loaded,
        CancellationToken cancellationToken)
    {
        var expectedRevision = loaded.Context is null ? (long?)null : loaded.Revision;
        if (store is IAsyncConcurrentSessionStore asyncConcurrent)
        {
            var (saved, _) = await asyncConcurrent
                .TrySaveAsync(sessionId, context, expectedRevision, cancellationToken).ConfigureAwait(false);
            if (!saved)
            {
                throw new SessionConcurrencyException(sessionId);
            }
            return;
        }
        if (store is IConcurrentSessionStore concurrent)
        {
            if (!concurrent.TrySave(sessionId, context, expectedRevision, out _))
            {
                throw new SessionConcurrencyException(sessionId);
            }
            return;
        }
        if (store is IAsyncSessionStore asyncStore)
        {
            await asyncStore.SaveAsync(sessionId, context, cancellationToken).ConfigureAwait(false);
            return;
        }
        await Task.Run(() => store.Save(sessionId, context), cancellationToken).ConfigureAwait(false);
    }
}
