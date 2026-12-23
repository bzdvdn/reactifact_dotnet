namespace Reactifact.Knowledge;

/// <summary>Persists embedding vectors by opaque string key.</summary>
public interface IEmbeddingCache
{
    /// <summary>Returns a cached vector, or null on a miss.</summary>
    IReadOnlyList<float>? Get(string key);

    /// <summary>Stores a vector under a key.</summary>
    void Set(string key, IReadOnlyList<float> vector);
}
