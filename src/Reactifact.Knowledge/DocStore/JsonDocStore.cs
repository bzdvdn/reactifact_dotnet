using System.Text.Json;

namespace Reactifact.Knowledge;

/// <summary>JSON-file incremental state store (zero infrastructure default).</summary>
public sealed class JsonDocStore : IDocStore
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

    private readonly object _gate = new();
    private readonly State _state;
    private const int RunHistory = 10;

    /// <summary>Creates a JSON doc store at the given path, loading existing state when present.</summary>
    public JsonDocStore(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        Path = System.IO.Path.GetFullPath(path);
        _state = Load();
    }

    /// <summary>Default JSON state path (<c>.reactifact/knowledge/state.json</c>).</summary>
    public static string DefaultPath() => System.IO.Path.Combine(".reactifact", "knowledge", "state.json");

    /// <inheritdoc />
    public string Path { get; }

    /// <inheritdoc />
    public DocEntry? Entry(string sourceId, string signature, string uri)
    {
        var entry = EntryOf(sourceId, signature, uri);
        return entry;
    }

    /// <inheritdoc />
    public int Commit(string sourceId, string signature, IReadOnlyDictionary<string, DocEntry> current)
    {
        lock (_gate)
        {
            var deleted = 0;
            if (_state.Sources.TryGetValue(sourceId, out var previous))
            {
                deleted = previous.Documents.Keys.Count(uri => !current.ContainsKey(uri));
            }
            var state = new SourceState { Signature = signature };
            foreach (var pair in current)
            {
                state.Documents[pair.Key] = new StoredEntry { Content = pair.Value.Content, Listing = pair.Value.Listing };
            }
            _state.Sources[sourceId] = state;
            return deleted;
        }
    }

    /// <inheritdoc />
    public void Save()
    {
        lock (_gate)
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
            var json = JsonSerializer.Serialize(_state, new JsonSerializerOptions(JsonDefaults.Options)
            {
                WriteIndented = true,
                Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            });
            var temporary = Path + ".tmp";
            File.WriteAllText(temporary, json + "\n");
            File.Move(temporary, Path, overwrite: true);
        }
    }

    /// <inheritdoc />
    public void RecordRun(string sourceId, RunRecord record)
    {
        lock (_gate)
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
        Save();
    }

    /// <inheritdoc />
    public IReadOnlyList<RunRecord> Runs(string sourceId)
    {
        lock (_gate)
        {
            return _state.Runs.TryGetValue(sourceId, out var history) ? history.ToArray() : [];
        }
    }

    /// <inheritdoc />
    public RunRecord? LastRun(string sourceId) => Runs(sourceId).FirstOrDefault();

    /// <inheritdoc />
    public IReadOnlyList<(string SourceId, int Documents)> Sources()
    {
        lock (_gate)
        {
            return _state.Sources.OrderBy(pair => pair.Key, StringComparer.Ordinal)
                .Select(pair => (pair.Key, pair.Value.Documents.Count)).ToArray();
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<Dictionary<string, object?>> Snapshot(int history = 10)
    {
        lock (_gate)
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
    }

    private DocEntry? EntryOf(string sourceId, string signature, string uri)
    {
        lock (_gate)
        {
            if (!_state.Sources.TryGetValue(sourceId, out var source) ||
                !string.Equals(source.Signature, signature, StringComparison.Ordinal) ||
                !source.Documents.TryGetValue(uri, out var entry))
            {
                return null;
            }
            return new DocEntry(entry.Content, entry.Listing);
        }
    }

    private State Load()
    {
        if (!File.Exists(Path))
        {
            return new State();
        }
        try
        {
            var state = JsonSerializer.Deserialize<State>(File.ReadAllText(Path), JsonDefaults.Options) ?? new State();
            state.Sources = new Dictionary<string, SourceState>(state.Sources, StringComparer.Ordinal);
            state.Runs = new Dictionary<string, List<RunRecord>>(state.Runs, StringComparer.Ordinal);
            return state;
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            throw new PipelineException($"invalid docstore state '{Path}': {ex.Message}", ex);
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
