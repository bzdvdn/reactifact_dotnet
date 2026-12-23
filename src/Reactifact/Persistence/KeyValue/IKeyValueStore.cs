namespace Reactifact;

/// <summary>Minimal string key/value backend used by recipes such as memory.</summary>
public interface IKeyValueStore
{
    /// <summary>Reads a value, or null when the key is absent.</summary>
    string? Get(string key);

    /// <summary>Writes a value under a key.</summary>
    void Set(string key, string value);

    /// <summary>Deletes a key; returns true when it existed.</summary>
    bool Delete(string key);

    /// <summary>Lists stored keys in ordinal order.</summary>
    IReadOnlyList<string> Keys();
}
