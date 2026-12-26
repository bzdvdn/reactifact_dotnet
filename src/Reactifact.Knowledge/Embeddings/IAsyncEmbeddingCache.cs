namespace Reactifact.Knowledge;

/// <summary>
/// Asynchronous embedding-vector cache contract. Built-in caches implement it
/// so <see cref="CachingEmbedder"/> does not block on file I/O.
/// </summary>
public interface IAsyncEmbeddingCache : IEmbeddingCache
{
    /// <summary>Returns a cached vector asynchronously, or null on a miss.</summary>
    ValueTask<IReadOnlyList<float>?> GetAsync(string key, CancellationToken cancellationToken = default);

    /// <summary>Stores a vector under a key asynchronously.</summary>
    ValueTask SetAsync(string key, IReadOnlyList<float> vector, CancellationToken cancellationToken = default);
}

/// <summary>
/// Async-first adapters over any <see cref="IEmbeddingCache"/>. Legacy
/// sync-only caches are offloaded with <c>Task.Run</c>.
/// </summary>
public static class EmbeddingCacheExtensions
{
    /// <summary>Reads a cached vector asynchronously.</summary>
    public static ValueTask<IReadOnlyList<float>?> GetAsync(
        this IEmbeddingCache cache, string key, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(cache);
        return cache is IAsyncEmbeddingCache asyncCache
            ? asyncCache.GetAsync(key, cancellationToken)
            : RunAsync(() => cache.Get(key), cancellationToken);
    }

    /// <summary>Stores a vector asynchronously.</summary>
    public static ValueTask SetAsync(
        this IEmbeddingCache cache,
        string key,
        IReadOnlyList<float> vector,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(cache);
        return cache is IAsyncEmbeddingCache asyncCache
            ? asyncCache.SetAsync(key, vector, cancellationToken)
            : RunAsync(() => cache.Set(key, vector), cancellationToken);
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
