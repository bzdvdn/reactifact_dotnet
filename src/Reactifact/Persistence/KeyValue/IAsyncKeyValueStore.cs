namespace Reactifact;

/// <summary>
/// Asynchronous key/value backend contract. Built-in stores implement this in
/// addition to the synchronous <see cref="IKeyValueStore"/> so <see cref="MemoryStore"/>
/// and other async callers never block on file I/O.
/// </summary>
public interface IAsyncKeyValueStore : IKeyValueStore
{
    /// <summary>Reads a value asynchronously, or null when the key is absent.</summary>
    ValueTask<string?> GetAsync(string key, CancellationToken cancellationToken = default);

    /// <summary>Writes a value under a key asynchronously.</summary>
    ValueTask SetAsync(string key, string value, CancellationToken cancellationToken = default);

    /// <summary>Deletes a key asynchronously; returns true when it existed.</summary>
    ValueTask<bool> DeleteAsync(string key, CancellationToken cancellationToken = default);

    /// <summary>Lists stored keys in ordinal order asynchronously.</summary>
    ValueTask<IReadOnlyList<string>> KeysAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Async-first extensions over any <see cref="IKeyValueStore"/>. Built-in async
/// stores override them through <see cref="IAsyncKeyValueStore"/>; synchronous
/// legacy stores are offloaded with <c>Task.Run</c> rather than blocking the async caller's thread.
/// </summary>
public static class KeyValueStoreExtensions
{
    /// <summary>Reads a value asynchronously.</summary>
    public static ValueTask<string?> GetAsync(
        this IKeyValueStore store, string key, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(store);
        return store is IAsyncKeyValueStore asyncStore
            ? asyncStore.GetAsync(key, cancellationToken)
            : RunAsync(() => store.Get(key), cancellationToken);
    }

    /// <summary>Writes a value asynchronously.</summary>
    public static ValueTask SetAsync(
        this IKeyValueStore store, string key, string value, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(store);
        return store is IAsyncKeyValueStore asyncStore
            ? asyncStore.SetAsync(key, value, cancellationToken)
            : RunAsync(() => store.Set(key, value), cancellationToken);
    }

    /// <summary>Deletes a key asynchronously.</summary>
    public static ValueTask<bool> DeleteAsync(
        this IKeyValueStore store, string key, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(store);
        return store is IAsyncKeyValueStore asyncStore
            ? asyncStore.DeleteAsync(key, cancellationToken)
            : RunAsync(() => store.Delete(key), cancellationToken);
    }

    /// <summary>Lists stored keys asynchronously.</summary>
    public static ValueTask<IReadOnlyList<string>> KeysAsync(
        this IKeyValueStore store, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(store);
        return store is IAsyncKeyValueStore asyncStore
            ? asyncStore.KeysAsync(cancellationToken)
            : RunAsync(store.Keys, cancellationToken);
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
