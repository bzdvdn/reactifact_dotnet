using System.Text.Json;

namespace Reactifact.Knowledge;

/// <summary>Persistent embedding cache stored as a JSON file.</summary>
public sealed class FileEmbeddingCache : IEmbeddingCache
{
    private readonly object _gate = new();
    private readonly string _path;
    private Dictionary<string, float[]>? _values;

    /// <summary>Creates a file-backed cache.</summary>
    public FileEmbeddingCache(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        _path = System.IO.Path.GetFullPath(path);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(_path)!);
    }

    /// <summary>Path of the cache file.</summary>
    public string Path => _path;

    /// <inheritdoc />
    public IReadOnlyList<float>? Get(string key)
    {
        lock (_gate)
        {
            return Load().TryGetValue(key, out var vector) ? vector : null;
        }
    }

    /// <inheritdoc />
    public void Set(string key, IReadOnlyList<float> vector)
    {
        lock (_gate)
        {
            Load()[key] = vector.ToArray();
            var temporary = _path + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(_values, JsonDefaults.Options));
            File.Move(temporary, _path, overwrite: true);
        }
    }

    private Dictionary<string, float[]> Load()
    {
        if (_values is not null)
        {
            return _values;
        }
        if (!File.Exists(_path))
        {
            _values = new Dictionary<string, float[]>(StringComparer.Ordinal);
            return _values;
        }
        var json = File.ReadAllText(_path);
        _values = string.IsNullOrWhiteSpace(json)
            ? new Dictionary<string, float[]>(StringComparer.Ordinal)
            : new Dictionary<string, float[]>(
                JsonSerializer.Deserialize<Dictionary<string, float[]>>(json, JsonDefaults.Options)
                ?? new Dictionary<string, float[]>(), StringComparer.Ordinal);
        return _values;
    }
}
