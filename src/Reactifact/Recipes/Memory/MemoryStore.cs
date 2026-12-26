using System.Text.Json;
using System.Text.RegularExpressions;

namespace Reactifact;

/// <summary>
/// Namespaced long-term memory over any <see cref="IKeyValueStore"/>: JSON
/// records with tags, TTL, deterministic keyword recall and outbox dispatch.
/// Async methods use <see cref="IAsyncKeyValueStore"/> when available and fall
/// back to thread-offloaded legacy synchronous backends.
/// </summary>
public sealed class MemoryStore : IOutboxDispatcher
{
    /// <summary>Outbox action kind handled by <see cref="DispatchAsync"/>.</summary>
    public const string MemoryAction = "memory.remember";

    private static readonly Regex TokenPattern = new(@"[a-z0-9а-яё]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private readonly IKeyValueStore _backend;
    private readonly string _prefix;
    private readonly Func<DateTimeOffset> _clock;
    private readonly Func<MemoryRecord, string, double> _searcher;
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>Creates a memory store.</summary>
    /// <param name="backend">Key/value backend.</param>
    /// <param name="namespace">Optional default namespace; required per operation when omitted.</param>
    /// <param name="prefix">Storage key prefix (default <c>memory</c>).</param>
    /// <param name="clock">Optional clock for TTL and timestamps.</param>
    /// <param name="searcher">Optional custom relevance scorer.</param>
    public MemoryStore(
        IKeyValueStore backend,
        string? @namespace = null,
        string prefix = "memory",
        Func<DateTimeOffset>? clock = null,
        Func<MemoryRecord, string, double>? searcher = null)
    {
        _backend = backend ?? throw new ArgumentNullException(nameof(backend));
        if (@namespace is not null && string.IsNullOrWhiteSpace(@namespace))
        {
            throw new ArgumentException("namespace must be non-empty when provided", nameof(@namespace));
        }
        ArgumentException.ThrowIfNullOrWhiteSpace(prefix);
        Namespace = @namespace;
        _prefix = prefix;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        _searcher = searcher ?? DefaultScore;
    }

    /// <summary>Default namespace applied when no per-operation namespace is supplied.</summary>
    public string? Namespace { get; }

    /// <summary>Backend storage.</summary>
    public IKeyValueStore Backend => _backend;

    /// <summary>Writes or replaces a record by explicit key.</summary>
    public async ValueTask<MemoryRecord> PutAsync(
        string key,
        IReadOnlyDictionary<string, object?>? value = null,
        string? @namespace = null,
        string? text = null,
        IReadOnlyDictionary<string, string>? tags = null,
        IReadOnlyDictionary<string, object?>? metadata = null,
        double? ttlSeconds = null,
        string? kind = null,
        string? sourceSession = null,
        string? sourceArtifact = null,
        int? sourceVersion = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        var ns = ResolveNamespace(@namespace);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var now = _clock();
            var existing = await LoadAsync(ns, key, cancellationToken).ConfigureAwait(false);
            var record = new MemoryRecord
            {
                Namespace = ns,
                Key = key,
                Value = value is null
                    ? existing?.Value is null ? new Dictionary<string, object?>() : new Dictionary<string, object?>(existing.Value)
                    : new Dictionary<string, object?>(value),
                Text = text ?? existing?.Text ?? "",
                Tags = tags is null
                    ? existing?.Tags is null ? new Dictionary<string, string>() : new Dictionary<string, string>(existing.Tags)
                    : new Dictionary<string, string>(tags),
                Metadata = metadata is null
                    ? existing?.Metadata is null ? new Dictionary<string, object?>() : new Dictionary<string, object?>(existing.Metadata)
                    : new Dictionary<string, object?>(metadata),
                Kind = kind ?? existing?.Kind ?? "fact",
                SourceSession = sourceSession ?? existing?.SourceSession ?? "",
                SourceArtifact = sourceArtifact ?? existing?.SourceArtifact ?? "",
                SourceVersion = sourceVersion ?? existing?.SourceVersion,
                CreatedAt = existing?.CreatedAt ?? now,
                UpdatedAt = now,
                ExpiresAt = ttlSeconds is { } ttl ? now.AddSeconds(ttl) : existing?.ExpiresAt,
            };
            await SaveAsync(ns, key, record, cancellationToken).ConfigureAwait(false);
            return record;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>High-level write deriving a stable key from text when omitted.</summary>
    public ValueTask<MemoryRecord> RememberAsync(
        string text,
        string? key = null,
        string? @namespace = null,
        IReadOnlyDictionary<string, string>? tags = null,
        IReadOnlyDictionary<string, object?>? metadata = null,
        double? ttlSeconds = null,
        string? kind = null,
        string? sourceSession = null,
        string? sourceArtifact = null,
        int? sourceVersion = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        var resolvedKey = string.IsNullOrWhiteSpace(key) ? StableKey(text) : key;
        var payload = new Dictionary<string, object?> { ["text"] = text };
        return PutAsync(resolvedKey, payload, @namespace, text, tags, metadata, ttlSeconds, kind ?? "fact",
            sourceSession, sourceArtifact, sourceVersion, cancellationToken);
    }

    /// <summary>Indexes a curated artifact, recording its session/id/version as provenance.</summary>
    public ValueTask<MemoryRecord> RememberArtifactAsync<T>(
        Artifact<T> artifact,
        string sourceSession,
        string? key = null,
        string? text = null,
        IReadOnlyDictionary<string, object?>? value = null,
        IReadOnlyDictionary<string, string>? tags = null,
        IReadOnlyDictionary<string, object?>? metadata = null,
        double? ttlSeconds = null,
        string? @namespace = null,
        string kind = "summary",
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(artifact);
        ArgumentNullException.ThrowIfNull(sourceSession);
        var searchable = text ?? ArtifactText(artifact);
        var resolvedValue = value ?? new Dictionary<string, object?>
        {
            ["artifact"] = artifact.Id,
            ["data_type"] = ArtifactTypes.IdOf(typeof(T)),
        };
        var resolvedKey = key ?? $"{typeof(T).Name.ToLowerInvariant()}:{artifact.Id}";
        return PutAsync(resolvedKey, resolvedValue, @namespace, searchable, tags, metadata, ttlSeconds, kind,
            sourceSession, artifact.Id, artifact.Version, cancellationToken);
    }

    /// <summary>Builds an outbox payload to be committed after the artifact commits.</summary>
    public MemoryWritePayload CreateWritePayload<T>(
        Artifact<T> artifact,
        string key,
        string sourceSession,
        string? text = null,
        IReadOnlyDictionary<string, string>? tags = null,
        double? ttlSeconds = null,
        string kind = "summary")
    {
        ArgumentNullException.ThrowIfNull(artifact);
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(sourceSession);
        return new MemoryWritePayload
        {
            Key = key,
            Text = text ?? ArtifactText(artifact),
            Kind = kind,
            Tags = tags is null ? new Dictionary<string, string>() : new Dictionary<string, string>(tags),
            TtlSeconds = ttlSeconds,
            SourceSession = sourceSession,
            SourceArtifact = artifact.Id,
            SourceVersion = artifact.Version,
            DataType = ArtifactTypes.IdOf(typeof(T)),
        };
    }

    /// <summary>Reads a record by key; expired records are removed and return null.</summary>
    public async ValueTask<MemoryRecord?> GetAsync(
        string key,
        string? @namespace = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        var ns = ResolveNamespace(@namespace);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var record = await LoadAsync(ns, key, cancellationToken).ConfigureAwait(false);
            if (record is null)
            {
                return null;
            }
            if (IsExpired(record, _clock()))
            {
                await _backend.DeleteAsync(StorageKey(ns, key), cancellationToken).ConfigureAwait(false);
                return null;
            }
            return record;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Deletes a record by key synchronously; prefer <see cref="DeleteAsync"/> in async code.</summary>
    public bool Delete(string key, string? @namespace = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        var ns = ResolveNamespace(@namespace);
        _gate.Wait();
        try
        {
            return _backend.Delete(StorageKey(ns, key));
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Deletes a record by key; returns true when it existed.</summary>
    public async ValueTask<bool> DeleteAsync(
        string key,
        string? @namespace = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        var ns = ResolveNamespace(@namespace);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await _backend.DeleteAsync(StorageKey(ns, key), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Lists unexpired records in a namespace, newest first.</summary>
    public async ValueTask<IReadOnlyList<MemoryRecord>> ListAsync(
        string? @namespace = null,
        string keyPrefix = "",
        CancellationToken cancellationToken = default)
    {
        var ns = ResolveNamespace(@namespace);
        var prefix = NamespacePrefix(ns);
        var now = _clock();
        var records = new List<MemoryRecord>();
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            foreach (var storageKey in await _backend.KeysAsync(cancellationToken).ConfigureAwait(false))
            {
                if (!storageKey.StartsWith(prefix, StringComparison.Ordinal))
                {
                    continue;
                }
                var record = Parse(await _backend.GetAsync(storageKey, cancellationToken).ConfigureAwait(false));
                if (record is null || IsExpired(record, now))
                {
                    continue;
                }
                if (keyPrefix.Length > 0 && !record.Key.StartsWith(keyPrefix, StringComparison.Ordinal))
                {
                    continue;
                }
                records.Add(record);
            }
        }
        finally
        {
            _gate.Release();
        }
        records.Sort((left, right) => right.UpdatedAt.CompareTo(left.UpdatedAt));
        return records;
    }

    /// <summary>Keyword-ranked records, filtered by tags; ties are newest first.</summary>
    public async ValueTask<IReadOnlyList<MemoryHit>> SearchAsync(
        string query,
        string? @namespace = null,
        int k = 5,
        double minScore = 0.0,
        IReadOnlyDictionary<string, string>? tags = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (k < 1)
        {
            return [];
        }
        var records = await ListAsync(@namespace, cancellationToken: cancellationToken).ConfigureAwait(false);
        if (tags is { Count: > 0 })
        {
            records = records.Where(record => tags.All(pair =>
                record.Tags.TryGetValue(pair.Key, out var value) &&
                string.Equals(value, pair.Value, StringComparison.Ordinal))).ToArray();
        }
        var hits = new List<MemoryHit>();
        foreach (var record in records)
        {
            var score = _searcher(record, query);
            if (query.Trim().Length > 0 && score <= 0)
            {
                continue;
            }
            if (score >= minScore)
            {
                hits.Add(new MemoryHit(record, score));
            }
        }
        return hits
            .OrderByDescending(hit => hit.Score)
            .ThenByDescending(hit => hit.Record.UpdatedAt)
            .Take(k)
            .ToArray();
    }

    /// <summary>Alias of <see cref="SearchAsync"/>.</summary>
    public ValueTask<IReadOnlyList<MemoryHit>> RecallAsync(
        string query,
        string? @namespace = null,
        int k = 5,
        double minScore = 0.0,
        IReadOnlyDictionary<string, string>? tags = null,
        CancellationToken cancellationToken = default) =>
        SearchAsync(query, @namespace, k, minScore, tags, cancellationToken);

    /// <summary>Deletes every record derived from one source session.</summary>
    public async ValueTask<int> ForgetSourceAsync(
        string sourceSession,
        string? @namespace = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceSession);
        var ns = ResolveNamespace(@namespace);
        var records = await ListAsync(ns, cancellationToken: cancellationToken).ConfigureAwait(false);
        var deleted = 0;
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            foreach (var record in records)
            {
                if (string.Equals(record.SourceSession, sourceSession, StringComparison.Ordinal) &&
                    await _backend.DeleteAsync(StorageKey(ns, record.Key), cancellationToken).ConfigureAwait(false))
                {
                    deleted++;
                }
            }
        }
        finally
        {
            _gate.Release();
        }
        return deleted;
    }

    /// <summary>Deletes every record in a namespace synchronously; prefer <see cref="ForgetAsync"/>.</summary>
    public int Forget(string? @namespace = null)
    {
        var ns = ResolveNamespace(@namespace);
        var prefix = NamespacePrefix(ns);
        var deleted = 0;
        _gate.Wait();
        try
        {
            foreach (var key in _backend.Keys())
            {
                if (key.StartsWith(prefix, StringComparison.Ordinal) && _backend.Delete(key))
                {
                    deleted++;
                }
            }
        }
        finally
        {
            _gate.Release();
        }
        return deleted;
    }

    /// <summary>Deletes every record in a namespace.</summary>
    public async ValueTask<int> ForgetAsync(
        string? @namespace = null,
        CancellationToken cancellationToken = default)
    {
        var ns = ResolveNamespace(@namespace);
        var prefix = NamespacePrefix(ns);
        var deleted = 0;
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            foreach (var key in await _backend.KeysAsync(cancellationToken).ConfigureAwait(false))
            {
                if (key.StartsWith(prefix, StringComparison.Ordinal) &&
                    await _backend.DeleteAsync(key, cancellationToken).ConfigureAwait(false))
                {
                    deleted++;
                }
            }
        }
        finally
        {
            _gate.Release();
        }
        return deleted;
    }

    /// <inheritdoc />
    public async ValueTask DispatchAsync(Artifact<PendingAction> action, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(action);
        cancellationToken.ThrowIfCancellationRequested();
        if (!string.Equals(action.Data.Kind, MemoryAction, StringComparison.Ordinal))
        {
            return;
        }
        var payload = action.Data.Payload switch
        {
            MemoryWritePayload typed => typed,
            JsonElement element => element.Deserialize<MemoryWritePayload>(JsonDefaults.Options),
            _ => null,
        } ?? throw new InvalidOperationException("memory action payload is invalid");
        if (string.IsNullOrWhiteSpace(payload.Key))
        {
            throw new InvalidOperationException("memory action is missing its key");
        }
        await PutAsync(
            payload.Key,
            new Dictionary<string, object?>
            {
                ["artifact"] = payload.SourceArtifact,
                ["data_type"] = payload.DataType,
            },
            text: payload.Text,
            tags: payload.Tags,
            ttlSeconds: payload.TtlSeconds,
            kind: payload.Kind,
            sourceSession: payload.SourceSession,
            sourceArtifact: payload.SourceArtifact,
            sourceVersion: payload.SourceVersion,
            cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    private string ResolveNamespace(string? @namespace)
    {
        var resolved = @namespace ?? Namespace;
        if (string.IsNullOrWhiteSpace(resolved))
        {
            throw new InvalidOperationException("MemoryStore needs a namespace on the store or per operation");
        }
        return resolved;
    }

    private string StorageKey(string @namespace, string key) =>
        $"{_prefix}:{Uri.EscapeDataString(@namespace)}:{Uri.EscapeDataString(key)}";

    private string NamespacePrefix(string @namespace) =>
        $"{_prefix}:{Uri.EscapeDataString(@namespace)}:";

    private async ValueTask<MemoryRecord?> LoadAsync(
        string @namespace, string key, CancellationToken cancellationToken) =>
        Parse(await _backend.GetAsync(StorageKey(@namespace, key), cancellationToken).ConfigureAwait(false));

    private async ValueTask SaveAsync(
        string @namespace, string key, MemoryRecord record, CancellationToken cancellationToken) =>
        await _backend.SetAsync(
            StorageKey(@namespace, key),
            JsonSerializer.Serialize(record, JsonDefaults.Options),
            cancellationToken).ConfigureAwait(false);

    private static MemoryRecord? Parse(string? json) =>
        string.IsNullOrWhiteSpace(json)
            ? null
            : JsonSerializer.Deserialize<MemoryRecord>(json, JsonDefaults.Options);

    private static bool IsExpired(MemoryRecord record, DateTimeOffset now) =>
        record.ExpiresAt is { } expires && expires <= now;

    private static string StableKey(string text)
    {
        var hash = Hashing.ContentHash(text.Trim());
        return "text:" + hash[..Math.Min(16, hash.Length)];
    }

    private static string ArtifactText<T>(Artifact<T> artifact)
    {
        var textProperty = typeof(T).GetProperty("Text");
        if (textProperty?.PropertyType == typeof(string) &&
            textProperty.GetValue(artifact.Data) is string text)
        {
            return text;
        }
        return JsonSerializer.Serialize(artifact.Data, JsonDefaults.Options);
    }

    private static double DefaultScore(MemoryRecord record, string query)
    {
        var text = string.IsNullOrEmpty(record.Text)
            ? JsonSerializer.Serialize(record.Value, JsonDefaults.Options)
            : record.Text;
        var terms = Tokens(query).ToArray();
        if (terms.Length == 0)
        {
            return 0;
        }
        var haystack = Tokens(text).ToHashSet(StringComparer.Ordinal);
        var matches = terms.Count(haystack.Contains);
        return matches == 0 ? 0 : (double)matches / terms.Length;
    }

    private static IEnumerable<string> Tokens(string text)
    {
        foreach (Match match in TokenPattern.Matches(text.ToLowerInvariant()))
        {
            var token = match.Value;
            if (token.Length > 4 && (token.EndsWith('s') || token.EndsWith('ы') || token.EndsWith('а')))
            {
                token = token[..^1];
            }
            yield return token;
        }
    }
}
