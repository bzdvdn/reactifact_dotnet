using System.Collections.Concurrent;

namespace Reactifact.Knowledge;

/// <summary>Per-process embedding cache.</summary>
public sealed class InMemoryEmbeddingCache : IEmbeddingCache
{
    private readonly ConcurrentDictionary<string, IReadOnlyList<float>> _store = new(StringComparer.Ordinal);

    /// <inheritdoc />
    public IReadOnlyList<float>? Get(string key) => _store.TryGetValue(key, out var vector) ? vector : null;

    /// <inheritdoc />
    public void Set(string key, IReadOnlyList<float> vector) => _store[key] = vector;
}
