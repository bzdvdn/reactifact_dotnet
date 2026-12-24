using System.Text.Json;

namespace Reactifact;

/// <summary>JSON-file key/value backend with atomic whole-file rewrites.</summary>
public sealed class FileKeyValueStore : IKeyValueStore
{
    private readonly object _gate = new();
    private readonly string _path;
    private Dictionary<string, string>? _values;

    /// <summary>Creates a file-backed store; the file is read lazily on first access.</summary>
    /// <param name="path">Path of the JSON state file.</param>
    public FileKeyValueStore(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        _path = System.IO.Path.GetFullPath(path);
    }

    /// <summary>Path of the JSON state file.</summary>
    public string Path => _path;

    /// <inheritdoc />
    public string? Get(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        lock (_gate)
        {
            return Load().TryGetValue(key, out var value) ? value : null;
        }
    }

    /// <inheritdoc />
    public void Set(string key, string value)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(value);
        lock (_gate)
        {
            Load()[key] = value;
            Save();
        }
    }

    /// <inheritdoc />
    public bool Delete(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        lock (_gate)
        {
            var removed = Load().Remove(key);
            if (removed)
            {
                Save();
            }
            return removed;
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<string> Keys()
    {
        lock (_gate)
        {
            return Load().Keys.OrderBy(key => key, StringComparer.Ordinal).ToArray();
        }
    }

    private Dictionary<string, string> Load()
    {
        if (_values is not null)
        {
            return _values;
        }
        if (!File.Exists(_path))
        {
            _values = new Dictionary<string, string>(StringComparer.Ordinal);
            return _values;
        }
        var json = File.ReadAllText(_path);
        _values = string.IsNullOrWhiteSpace(json)
            ? new Dictionary<string, string>(StringComparer.Ordinal)
            : JsonSerializer.Deserialize<Dictionary<string, string>>(json, JsonDefaults.Options)
              ?? new Dictionary<string, string>(StringComparer.Ordinal);
        _values = new Dictionary<string, string>(_values, StringComparer.Ordinal);
        return _values;
    }

    private void Save()
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(_path)!);
        var temporary = _path + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(_values, JsonDefaults.Options));
        File.Move(temporary, _path, overwrite: true);
    }
}
