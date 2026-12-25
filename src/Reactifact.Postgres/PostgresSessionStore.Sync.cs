namespace Reactifact.Postgres;

// Synchronous ISessionStore adapters. They block the calling thread on the async
// implementation; use SaveAsync/LoadAsync/TrySaveAsync/DeleteAsync/ListAsync in
// ASP.NET Core and other async hosts.
public sealed partial class PostgresSessionStore
{
    /// <inheritdoc />
    public void Save(string sessionId, Context context) =>
        SaveAsync(sessionId, context).AsTask().GetAwaiter().GetResult();

    /// <inheritdoc />
    public Context? Load(string sessionId) => LoadVersioned(sessionId, out _);

    /// <inheritdoc />
    public Context? LoadVersioned(string sessionId, out long revision)
    {
        var (context, loadedRevision) = LoadVersionedAsync(sessionId).AsTask().GetAwaiter().GetResult();
        revision = loadedRevision;
        return context;
    }

    /// <inheritdoc />
    public bool TrySave(string sessionId, Context context, long? expectedRevision, out long revision)
    {
        var (saved, savedRevision) = TrySaveAsync(sessionId, context, expectedRevision)
            .AsTask().GetAwaiter().GetResult();
        revision = savedRevision;
        return saved;
    }

    /// <inheritdoc />
    public bool Delete(string sessionId) =>
        DeleteAsync(sessionId).AsTask().GetAwaiter().GetResult();

    /// <inheritdoc />
    public IReadOnlyList<string> List() => ListAsync().AsTask().GetAwaiter().GetResult();
}
