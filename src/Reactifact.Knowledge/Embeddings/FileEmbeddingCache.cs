using System.Text;
using System.Text.Json;

namespace Reactifact.Knowledge;

/// <summary>Persistent embedding cache stored as a JSON file with async I/O.</summary>
public sealed class FileEmbeddingCache : IAsyncEmbeddingCache
{
    private readonly SemaphoreSlim _gate = new(1, 1);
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
        _gate.Wait();
        try
        {
            return Load().TryGetValue(key, out var vector) ? vector : null;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<float>?> GetAsync(
        string key, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var values = await LoadAsync(cancellationToken).ConfigureAwait(false);
            return values.TryGetValue(key, out var vector) ? vector : null;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public void Set(string key, IReadOnlyList<float> vector)
    {
        _gate.Wait();
        try
        {
            Load()[key] = vector.ToArray();
            Save();
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public async ValueTask SetAsync(
        string key, IReadOnlyList<float> vector, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var values = await LoadAsync(cancellationToken).ConfigureAwait(false);
            values[key] = vector.ToArray();
            await SaveAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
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
        return Parse(File.ReadAllText(_path, Encoding.UTF8));
    }

    private async ValueTask<Dictionary<string, float[]>> LoadAsync(CancellationToken cancellationToken)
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
        var json = await File.ReadAllTextAsync(_path, Encoding.UTF8, cancellationToken).ConfigureAwait(false);
        return Parse(json);
    }

    private Dictionary<string, float[]> Parse(string json)
    {
        _values = string.IsNullOrWhiteSpace(json)
            ? new Dictionary<string, float[]>(StringComparer.Ordinal)
            : new Dictionary<string, float[]>(
                JsonSerializer.Deserialize<Dictionary<string, float[]>>(json, JsonDefaults.Options)
                ?? new Dictionary<string, float[]>(), StringComparer.Ordinal);
        return _values;
    }

    private void Save() => WriteAtomic();

    private async ValueTask SaveAsync(CancellationToken cancellationToken)
    {
        var temporary = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllTextAsync(
                temporary, JsonSerializer.Serialize(_values, JsonDefaults.Options), new UTF8Encoding(false),
                cancellationToken).ConfigureAwait(false);
            File.Move(temporary, _path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary))
            {
                File.Delete(temporary);
            }
        }
    }

    private void WriteAtomic()
    {
        var temporary = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(_values, JsonDefaults.Options), new UTF8Encoding(false));
            File.Move(temporary, _path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary))
            {
                File.Delete(temporary);
            }
        }
    }
}
