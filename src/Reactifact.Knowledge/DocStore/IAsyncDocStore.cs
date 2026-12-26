namespace Reactifact.Knowledge;

/// <summary>
/// Asynchronous incremental-ingestion state contract. Implementations perform
/// non-blocking state I/O; the synchronous <see cref="IDocStore"/> members
/// remain convenience wrappers for scripts/tests.
/// </summary>
public interface IAsyncDocStore : IDocStore
{
    /// <summary>Returns the stored fingerprint for a URI asynchronously, or null.</summary>
    ValueTask<DocEntry?> EntryAsync(
        string sourceId, string signature, string uri, CancellationToken cancellationToken = default);

    /// <summary>Replaces one source's state asynchronously; returns how many documents disappeared.</summary>
    ValueTask<int> CommitAsync(
        string sourceId,
        string signature,
        IReadOnlyDictionary<string, DocEntry> current,
        CancellationToken cancellationToken = default);

    /// <summary>Flushes pending state asynchronously (no-op for transactional backends).</summary>
    ValueTask SaveAsync(CancellationToken cancellationToken = default);

    /// <summary>Appends a run record asynchronously and prunes per-source history.</summary>
    ValueTask RecordRunAsync(
        string sourceId, RunRecord record, CancellationToken cancellationToken = default);
}

/// <summary>
/// Async-first adapters over any <see cref="IDocStore"/>. Built-in async stores
/// override them through <see cref="IAsyncDocStore"/>; legacy sync-only stores
/// are offloaded with <c>Task.Run</c> instead of blocking the pipeline thread.
/// </summary>
public static class DocStoreExtensions
{
    /// <summary>Reads an entry asynchronously.</summary>
    public static ValueTask<DocEntry?> EntryAsync(
        this IDocStore store,
        string sourceId,
        string signature,
        string uri,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(store);
        return store is IAsyncDocStore asyncStore
            ? asyncStore.EntryAsync(sourceId, signature, uri, cancellationToken)
            : RunAsync(() => store.Entry(sourceId, signature, uri), cancellationToken);
    }

    /// <summary>Commits one source's state asynchronously.</summary>
    public static ValueTask<int> CommitAsync(
        this IDocStore store,
        string sourceId,
        string signature,
        IReadOnlyDictionary<string, DocEntry> current,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(store);
        return store is IAsyncDocStore asyncStore
            ? asyncStore.CommitAsync(sourceId, signature, current, cancellationToken)
            : RunAsync(() => store.Commit(sourceId, signature, current), cancellationToken);
    }

    /// <summary>Flushes pending state asynchronously.</summary>
    public static ValueTask SaveAsync(this IDocStore store, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(store);
        return store is IAsyncDocStore asyncStore
            ? asyncStore.SaveAsync(cancellationToken)
            : RunAsync(store.Save, cancellationToken);
    }

    /// <summary>Appends a run record asynchronously.</summary>
    public static ValueTask RecordRunAsync(
        this IDocStore store,
        string sourceId,
        RunRecord record,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(store);
        return store is IAsyncDocStore asyncStore
            ? asyncStore.RecordRunAsync(sourceId, record, cancellationToken)
            : RunAsync(() => store.RecordRun(sourceId, record), cancellationToken);
    }

    private static async ValueTask<T> RunAsync<T>(Func<T> work, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return await Task.Run(work, cancellationToken).ConfigureAwait(false);
    }

    private static async ValueTask RunAsync(Action work, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await Task.Run(work, cancellationToken).ConfigureAwait(false);
    }
}
