using System.Collections.Concurrent;

namespace Reactifact.Knowledge;

/// <summary>Per-process embedding cache.</summary>
public sealed class InMemoryEmbeddingCache : IAsyncEmbeddingCache
{
    private readonly ConcurrentDictionary<string, IReadOnlyList<float>> _store = new(StringComparer.Ordinal);

    /// <inheritdoc />
    public IReadOnlyList<float>? Get(string key) => _store.TryGetValue(key, out var vector) ? vector : null;

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<float>?> GetAsync(string key, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(Get(key));
    }

    /// <inheritdoc />
    public void Set(string key, IReadOnlyList<float> vector) => _store[key] = vector;

    /// <inheritdoc />
    public ValueTask SetAsync(string key, IReadOnlyList<float> vector, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Set(key, vector);
        return ValueTask.CompletedTask;
    }
}
