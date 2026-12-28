namespace Reactifact;

/// <summary>Exact-match key/value cache used by LLM response caching wrappers.</summary>
public interface ILLMResponseCache
{
    /// <summary>Reads a serialized value by cache key.</summary>
    bool TryGet(string key, out string value);

    /// <summary>Stores a serialized value by cache key.</summary>
    void Set(string key, string value);
}
