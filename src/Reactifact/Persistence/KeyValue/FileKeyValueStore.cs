using System.Text;
using System.Text.Json;

namespace Reactifact;

/// <summary>JSON-file key/value backend with atomic whole-file rewrites and async I/O.</summary>
public sealed class FileKeyValueStore : IAsyncKeyValueStore
{
    private readonly SemaphoreSlim _gate = new(1, 1);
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
        _gate.Wait();
        try
        {
            return Load().TryGetValue(key, out var value) ? value : null;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public async ValueTask<string?> GetAsync(string key, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(key);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var values = await LoadAsync(cancellationToken).ConfigureAwait(false);
            return values.TryGetValue(key, out var value) ? value : null;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public void Set(string key, string value)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(value);
        _gate.Wait();
        try
        {
            Load()[key] = value;
            Save();
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public async ValueTask SetAsync(string key, string value, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(value);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var values = await LoadAsync(cancellationToken).ConfigureAwait(false);
            values[key] = value;
            await SaveAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public bool Delete(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        _gate.Wait();
        try
        {
            var removed = Load().Remove(key);
            if (removed)
            {
                Save();
            }
            return removed;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public async ValueTask<bool> DeleteAsync(string key, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(key);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var values = await LoadAsync(cancellationToken).ConfigureAwait(false);
            var removed = values.Remove(key);
            if (removed)
            {
                await SaveAsync(cancellationToken).ConfigureAwait(false);
            }
            return removed;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<string> Keys()
    {
        _gate.Wait();
        try
        {
            return Load().Keys.OrderBy(key => key, StringComparer.Ordinal).ToArray();
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<string>> KeysAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var values = await LoadAsync(cancellationToken).ConfigureAwait(false);
            return values.Keys.OrderBy(key => key, StringComparer.Ordinal).ToArray();
        }
        finally
        {
            _gate.Release();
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
        return Parse(json);
    }

    private async ValueTask<Dictionary<string, string>> LoadAsync(CancellationToken cancellationToken)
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
        var json = await File.ReadAllTextAsync(_path, Encoding.UTF8, cancellationToken).ConfigureAwait(false);
        return Parse(json);
    }

    private Dictionary<string, string> Parse(string json)
    {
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

    private async ValueTask SaveAsync(CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(_path)!);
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
}
