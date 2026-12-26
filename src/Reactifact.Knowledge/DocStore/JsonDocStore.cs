using System.Text;
using System.Text.Json;

namespace Reactifact.Knowledge;

/// <summary>JSON-file incremental state store (zero infrastructure default).</summary>
public sealed class JsonDocStore : IAsyncDocStore
{
    private sealed class State
    {
        public int Version { get; set; } = 2;
        public Dictionary<string, SourceState> Sources { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, List<RunRecord>> Runs { get; set; } = new(StringComparer.Ordinal);
    }

    private sealed class SourceState
    {
        public string Signature { get; set; } = "";
        public Dictionary<string, StoredEntry> Documents { get; set; } = new(StringComparer.Ordinal);
    }

    private sealed class StoredEntry
    {
        public string Content { get; set; } = "";
        public string? Listing { get; set; }
    }

    private static readonly JsonSerializerOptions WriteOptions = new(JsonDefaults.Options)
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly State _state;
    private const int RunHistory = 10;

    /// <summary>Creates a JSON doc store at the given path, loading existing state when present.</summary>
    public JsonDocStore(string path) : this(NormalizePath(path), LoadSync(NormalizePath(path)))
    {
    }

    private JsonDocStore(string path, State state)
    {
        Path = path;
        _state = state;
    }

    /// <summary>Opens a JSON doc store asynchronously, reading existing state without blocking.</summary>
    public static async ValueTask<JsonDocStore> OpenAsync(
        string path,
        CancellationToken cancellationToken = default)
    {
        var fullPath = NormalizePath(path);
        cancellationToken.ThrowIfCancellationRequested();
        if (!File.Exists(fullPath))
        {
            return new JsonDocStore(fullPath, new State());
        }
        string json;
        try
        {
            json = await File.ReadAllTextAsync(fullPath, Encoding.UTF8, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new PipelineException($"cannot read docstore state '{fullPath}': {ex.Message}", ex);
        }
        return new JsonDocStore(fullPath, ParseState(json, fullPath));
    }

    /// <summary>Default JSON state path (<c>.reactifact/knowledge/state.json</c>).</summary>
    public static string DefaultPath() => System.IO.Path.Combine(".reactifact", "knowledge", "state.json");

    /// <inheritdoc />
    public string Path { get; }

    /// <inheritdoc />
    public DocEntry? Entry(string sourceId, string signature, string uri)
    {
        _gate.Wait();
        try
        {
            return EntryCore(sourceId, signature, uri);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public async ValueTask<DocEntry?> EntryAsync(
        string sourceId, string signature, string uri, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return EntryCore(sourceId, signature, uri);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public int Commit(string sourceId, string signature, IReadOnlyDictionary<string, DocEntry> current)
    {
        _gate.Wait();
        try
        {
            return CommitCore(sourceId, signature, current);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public async ValueTask<int> CommitAsync(
        string sourceId,
        string signature,
        IReadOnlyDictionary<string, DocEntry> current,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return CommitCore(sourceId, signature, current);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public void Save()
    {
        _gate.Wait();
        try
        {
            SaveCore();
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public async ValueTask SaveAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await SaveCoreAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public void RecordRun(string sourceId, RunRecord record)
    {
        _gate.Wait();
        try
        {
            AppendRunCore(sourceId, record);
            SaveCore();
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public async ValueTask RecordRunAsync(
        string sourceId, RunRecord record, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            AppendRunCore(sourceId, record);
            await SaveCoreAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<RunRecord> Runs(string sourceId)
    {
        _gate.Wait();
        try
        {
            return RunsCore(sourceId);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public RunRecord? LastRun(string sourceId) => Runs(sourceId).FirstOrDefault();

    /// <inheritdoc />
    public IReadOnlyList<(string SourceId, int Documents)> Sources()
    {
        _gate.Wait();
        try
        {
            return _state.Sources.OrderBy(pair => pair.Key, StringComparer.Ordinal)
                .Select(pair => (pair.Key, pair.Value.Documents.Count)).ToArray();
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<Dictionary<string, object?>> Snapshot(int history = 10)
    {
        _gate.Wait();
        try
        {
            return _state.Sources.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => new Dictionary<string, object?>
            {
                ["source_id"] = pair.Key,
                ["signature"] = pair.Value.Signature,
                ["documents"] = pair.Value.Documents.Count,
                ["runs"] = (_state.Runs.TryGetValue(pair.Key, out var runs) ? runs : [])
                    .Take(history)
                    .Select(ToDictionary)
                    .ToArray(),
            }).ToArray();
        }
        finally
        {
            _gate.Release();
        }
    }

    private DocEntry? EntryCore(string sourceId, string signature, string uri)
    {
        if (!_state.Sources.TryGetValue(sourceId, out var source) ||
            !string.Equals(source.Signature, signature, StringComparison.Ordinal) ||
            !source.Documents.TryGetValue(uri, out var entry))
        {
            return null;
        }
        return new DocEntry(entry.Content, entry.Listing);
    }

    private int CommitCore(
        string sourceId, string signature, IReadOnlyDictionary<string, DocEntry> current)
    {
        var deleted = 0;
        if (_state.Sources.TryGetValue(sourceId, out var previous))
        {
            deleted = previous.Documents.Keys.Count(uri => !current.ContainsKey(uri));
        }
        var state = new SourceState { Signature = signature };
        foreach (var pair in current)
        {
            state.Documents[pair.Key] = new StoredEntry
            {
                Content = pair.Value.Content,
                Listing = pair.Value.Listing,
            };
        }
        _state.Sources[sourceId] = state;
        return deleted;
    }

    private void AppendRunCore(string sourceId, RunRecord record)
    {
        if (!_state.Runs.TryGetValue(sourceId, out var history))
        {
            history = [];
            _state.Runs[sourceId] = history;
        }
        history.Insert(0, record);
        if (history.Count > RunHistory)
        {
            history.RemoveRange(RunHistory, history.Count - RunHistory);
        }
    }

    private IReadOnlyList<RunRecord> RunsCore(string sourceId) =>
        _state.Runs.TryGetValue(sourceId, out var history) ? history.ToArray() : [];

    private void SaveCore()
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
        var json = JsonSerializer.Serialize(_state, WriteOptions);
        var temporary = Path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, json + "\n", new UTF8Encoding(false));
            File.Move(temporary, Path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary))
            {
                File.Delete(temporary);
            }
        }
    }

    private async ValueTask SaveCoreAsync(CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
        var json = JsonSerializer.Serialize(_state, WriteOptions);
        var temporary = Path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllTextAsync(temporary, json + "\n", new UTF8Encoding(false), cancellationToken)
                .ConfigureAwait(false);
            File.Move(temporary, Path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary))
            {
                File.Delete(temporary);
            }
        }
    }

    private static string NormalizePath(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return System.IO.Path.GetFullPath(path);
    }

    private static State LoadSync(string path)
    {
        if (!File.Exists(path))
        {
            return new State();
        }
        try
        {
            return ParseState(File.ReadAllText(path, Encoding.UTF8), path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new PipelineException($"cannot read docstore state '{path}': {ex.Message}", ex);
        }
    }

    private static State ParseState(string json, string path)
    {
        try
        {
            var state = JsonSerializer.Deserialize<State>(json, JsonDefaults.Options) ?? new State();
            state.Sources = new Dictionary<string, SourceState>(state.Sources, StringComparer.Ordinal);
            state.Runs = new Dictionary<string, List<RunRecord>>(state.Runs, StringComparer.Ordinal);
            return state;
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            throw new PipelineException($"invalid docstore state '{path}': {ex.Message}", ex);
        }
    }

    private static Dictionary<string, object?> ToDictionary(RunRecord record) => new()
    {
        ["at"] = record.At,
        ["ok"] = record.Ok,
        ["error"] = record.Error,
        ["duration_seconds"] = record.DurationSeconds,
        ["documents"] = record.Documents,
        ["chunks"] = record.Chunks,
        ["changed"] = record.Changed,
        ["skipped"] = record.Skipped,
        ["deleted"] = record.Deleted,
        ["embed_cache_hits"] = record.EmbedCacheHits,
        ["embed_cache_misses"] = record.EmbedCacheMisses,
    };
}
