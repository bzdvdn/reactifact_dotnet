namespace Reactifact;

/// <summary>
/// Async-first convenience adapters for trace stores. Built-in stores override
/// these through <see cref="IAsyncTraceStore"/>, <see cref="IAsyncTraceQueryStore"/>
/// and <see cref="IAsyncTraceReviewStore"/>; legacy synchronous stores still work
/// in async code because their synchronous calls are offloaded with
/// <see cref="Task.Run{TResult}(Func{TResult}, CancellationToken)"/> instead of
/// blocking the caller thread.
/// </summary>
public static class TraceStoreExtensions
{
    /// <summary>Stores a trace asynchronously, offloading synchronous legacy stores.</summary>
    public static ValueTask SaveAsync(
        this ITraceStore store, RunTrace trace, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(store);
        return store is IAsyncTraceStore asyncStore
            ? asyncStore.SaveAsync(trace, cancellationToken)
            : RunAsync(() => store.Save(trace), cancellationToken);
    }

    /// <summary>Returns the latest trace asynchronously.</summary>
    public static ValueTask<RunTrace?> LatestAsync(
        this ITraceStore store, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(store);
        return store is IAsyncTraceStore asyncStore
            ? asyncStore.LatestAsync(cancellationToken)
            : RunAsync(store.Latest, cancellationToken);
    }

    /// <summary>Returns a trace by id asynchronously.</summary>
    public static ValueTask<RunTrace?> GetAsync(
        this ITraceStore store, string id, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(store);
        return store is IAsyncTraceStore asyncStore
            ? asyncStore.GetAsync(id, cancellationToken)
            : RunAsync(() => store.Get(id), cancellationToken);
    }

    /// <summary>Lists saved traces asynchronously.</summary>
    public static ValueTask<IReadOnlyList<RunTrace>> ListAsync(
        this ITraceStore store, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(store);
        return store is IAsyncTraceStore asyncStore
            ? asyncStore.ListAsync(cancellationToken)
            : RunAsync(store.List, cancellationToken);
    }

    /// <summary>Clears saved traces asynchronously.</summary>
    public static ValueTask ClearAsync(
        this ITraceStore store, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(store);
        return store is IAsyncTraceStore asyncStore
            ? asyncStore.ClearAsync(cancellationToken)
            : RunAsync(store.Clear, cancellationToken);
    }

    /// <summary>Runs a filtered trace query asynchronously.</summary>
    public static ValueTask<TracePage> QueryAsync(
        this ITraceQueryStore store, TraceQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(store);
        return store is IAsyncTraceQueryStore asyncStore
            ? asyncStore.QueryAsync(query, cancellationToken)
            : RunAsync(() => store.Query(query), cancellationToken);
    }

    /// <summary>Lists reviewer tags asynchronously.</summary>
    public static ValueTask<IReadOnlyList<TraceTag>> ListTagsAsync(
        this ITraceReviewStore store, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(store);
        return store is IAsyncTraceReviewStore asyncStore
            ? asyncStore.ListTagsAsync(cancellationToken)
            : RunAsync(store.ListTags, cancellationToken);
    }

    /// <summary>Tags runs asynchronously.</summary>
    public static ValueTask<int> TagRunsAsync(
        this ITraceReviewStore store,
        IReadOnlyList<string> runIds,
        string tag,
        string note = "",
        string color = "",
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(store);
        return store is IAsyncTraceReviewStore asyncStore
            ? asyncStore.TagRunsAsync(runIds, tag, note, color, cancellationToken)
            : RunAsync(() => store.TagRuns(runIds, tag, note, color), cancellationToken);
    }

    /// <summary>Removes a tag from runs asynchronously.</summary>
    public static ValueTask<int> UntagRunsAsync(
        this ITraceReviewStore store,
        IReadOnlyList<string> runIds,
        string tag,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(store);
        return store is IAsyncTraceReviewStore asyncStore
            ? asyncStore.UntagRunsAsync(runIds, tag, cancellationToken)
            : RunAsync(() => store.UntagRuns(runIds, tag), cancellationToken);
    }

    /// <summary>Sets or updates a tag color asynchronously.</summary>
    public static ValueTask SetTagColorAsync(
        this ITraceReviewStore store,
        string name,
        string color,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(store);
        return store is IAsyncTraceReviewStore asyncStore
            ? asyncStore.SetTagColorAsync(name, color, cancellationToken)
            : RunAsync(() => store.SetTagColor(name, color), cancellationToken);
    }

    /// <summary>Renames a tag asynchronously.</summary>
    public static ValueTask RenameTagAsync(
        this ITraceReviewStore store,
        string oldName,
        string newName,
        string? color = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(store);
        return store is IAsyncTraceReviewStore asyncStore
            ? asyncStore.RenameTagAsync(oldName, newName, color, cancellationToken)
            : RunAsync(() => store.RenameTag(oldName, newName, color), cancellationToken);
    }

    /// <summary>Deletes a tag asynchronously.</summary>
    public static ValueTask DeleteTagAsync(
        this ITraceReviewStore store,
        string name,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(store);
        return store is IAsyncTraceReviewStore asyncStore
            ? asyncStore.DeleteTagAsync(name, cancellationToken)
            : RunAsync(() => store.DeleteTag(name), cancellationToken);
    }

    /// <summary>Lists annotations for a trace asynchronously.</summary>
    public static ValueTask<IReadOnlyList<TraceTagAssignment>> AnnotationsAsync(
        this ITraceReviewStore store,
        string traceId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(store);
        return store is IAsyncTraceReviewStore asyncStore
            ? asyncStore.AnnotationsAsync(traceId, cancellationToken)
            : RunAsync(() => store.Annotations(traceId), cancellationToken);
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
