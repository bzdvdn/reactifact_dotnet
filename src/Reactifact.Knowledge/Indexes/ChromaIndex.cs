using System.Net;
using System.Text;
using System.Text.Json;

namespace Reactifact.Knowledge;

/// <summary>
/// ChromaDB index speaking the Chroma HTTP v1 collection API (create-on-demand,
/// cosine distance, deterministic ids, per-source reconciliation and ACL filtering).
/// </summary>
public sealed class ChromaIndex : IIndexer, IBatchIndexer, ICountableIndex, IDisposable, IAsyncDisposable
{
    private const int UpsertBatchSize = 500;
    private const int CandidateFactor = 4;
    private const string PayloadUri = "__uri";
    private const string PayloadSource = "__source";
    private const string PayloadHash = "__hash";
    private const string PayloadDocumentId = "__document_id";
    private const string PayloadAcl = "__acl";
    private const string PayloadMetadata = "__metadata";
    private const string PayloadSchema = "__schema";
    private const int SchemaVersion = 1;
    private readonly string _url;
    private readonly string _collection;
    private readonly HttpClient _client;
    private readonly bool _ownsClient;
    private readonly OutboundHttpPolicy _httpPolicy;
    private readonly SemaphoreSlim _collectionGate = new(1, 1);
    private int _dimensions;
    private string? _collectionId;

    /// <summary>Creates a Chroma HTTP v1 index.</summary>
    public ChromaIndex(
        string url = "http://localhost:8000",
        string collection = "knowledge",
        int? dimensions = null,
        TimeSpan? timeout = null,
        HttpClient? client = null,
        OutboundHttpPolicy? httpPolicy = null)
    {
        _httpPolicy = httpPolicy ?? OutboundHttpPolicy.AllowLocal;
        ArgumentException.ThrowIfNullOrWhiteSpace(url);
        ArgumentException.ThrowIfNullOrWhiteSpace(collection);
        if (dimensions is < 1)
        {
            throw new ConfigException("dimensions must be >= 1");
        }
        _url = url.TrimEnd('/');
        OutboundHttpGuard.ValidateUri(_url, _httpPolicy, nameof(url));
        _collection = collection;
        _dimensions = dimensions ?? 0;
        if (client is not null)
        {
            _client = client;
            _ownsClient = false;
        }
        else
        {
            _client = OutboundHttpGuard.CreateClient(timeout ?? TimeSpan.FromSeconds(30), _httpPolicy);
            _ownsClient = true;
        }
    }

    /// <summary>Collection name.</summary>
    public string Collection => _collection;

    /// <summary>Pipeline fingerprint for this collection and URL.</summary>
    public string Signature => $"chroma:{_collection}:{_url}";

    /// <summary>Disposes the owned HTTP client.</summary>
    public void Dispose()
    {
        if (_ownsClient)
        {
            _client.Dispose();
        }
    }

    /// <summary>Disposes the owned HTTP client asynchronously (parity with Python <c>aclose()</c>).</summary>
    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public ValueTask UpsertAsync(Chunk chunk, IReadOnlyList<float> vector, string sourceId, string artifactHash,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(chunk);
        return UpsertBatchAsync([(chunk, vector, artifactHash)], sourceId, cancellationToken);
    }

    /// <inheritdoc />
    public async ValueTask UpsertBatchAsync(
        IReadOnlyList<(Chunk Chunk, IReadOnlyList<float> Vector, string ArtifactHash)> items,
        string sourceId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (items.Count == 0)
        {
            return;
        }
        foreach (var (chunk, vector, _) in items)
        {
            _dimensions = VectorMath.CheckDimensions(_dimensions == 0 ? null : _dimensions, vector, "chroma");
            ValidateMetadata(chunk.Metadata);
        }
        var collectionId = await EnsureCollectionAsync(cancellationToken).ConfigureAwait(false);
        var ids = items.Select(item => PointIds.ChunkPointId(item.Chunk).ToString()).ToArray();
        var embeddings = items.Select(item => item.Vector).ToArray();
        var documents = items.Select(item => item.Chunk.Text).ToArray();
        var metadatas = items.Select(item => Metadata(item.Chunk, sourceId, item.ArtifactHash)).ToArray();
        for (var start = 0; start < ids.Length; start += UpsertBatchSize)
        {
            var stop = Math.Min(ids.Length, start + UpsertBatchSize);
            await RequestAsync(HttpMethod.Post, $"/api/v1/collections/{Uri.EscapeDataString(collectionId)}/upsert",
                new Dictionary<string, object?>
                {
                    ["ids"] = ids[start..stop],
                    ["embeddings"] = embeddings[start..stop],
                    ["documents"] = documents[start..stop],
                    ["metadatas"] = metadatas[start..stop],
                }, allowNotFound: false, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public async ValueTask ReconcileAsync(string sourceId, IReadOnlyDictionary<string, string> current,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceId);
        ArgumentNullException.ThrowIfNull(current);
        var collectionId = await EnsureCollectionAsync(cancellationToken).ConfigureAwait(false);
        var page = await RequestAsync(HttpMethod.Post, $"/api/v1/collections/{Uri.EscapeDataString(collectionId)}/get",
            new Dictionary<string, object?>
            {
                ["where"] = new Dictionary<string, object?> { [PayloadSource] = sourceId },
                ["include"] = new[] { "metadatas" },
            }, allowNotFound: true, cancellationToken).ConfigureAwait(false);
        if (page is null)
        {
            return;
        }
        var ids = ReadArray(page.Value, "ids");
        var metadatas = ReadArray(page.Value, "metadatas");
        var stale = new List<string>();
        for (var index = 0; index < ids.Count; index++)
        {
            var id = AsString(ids[index]);
            var metadata = index < metadatas.Count && metadatas[index] is JsonElement { ValueKind: JsonValueKind.Object } element
                ? element
                : default;
            if (metadata.ValueKind != JsonValueKind.Object)
            {
                continue;
            }
            var uri = metadata.TryGetProperty(PayloadUri, out var uriElement) ? AsString(uriElement) : "";
            var hash = metadata.TryGetProperty(PayloadHash, out var hashElement) ? AsString(hashElement) : "";
            if (uri.Length == 0 || !current.TryGetValue(uri, out var expected) ||
                !string.Equals(expected, hash, StringComparison.Ordinal))
            {
                stale.Add(id);
            }
        }
        if (stale.Count > 0)
        {
            await RequestAsync(HttpMethod.Post, $"/api/v1/collections/{Uri.EscapeDataString(collectionId)}/delete",
                new Dictionary<string, object?> { ["ids"] = stale }, allowNotFound: true, cancellationToken)
                .ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<SearchHit>> SearchAsync(IReadOnlyList<float> vector, IndexQuery? query = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(vector);
        query ??= new IndexQuery();
        var collectionId = await EnsureCollectionAsync(cancellationToken).ConfigureAwait(false);
        var available = await CountAsync(cancellationToken).ConfigureAwait(false);
        if (available == 0)
        {
            return [];
        }
        if (_dimensions != 0)
        {
            VectorMath.CheckDimensions(_dimensions, vector, "chroma");
        }
        var overFetch = query.Principals is not null ? Math.Max(0, query.TopK) * CandidateFactor : Math.Max(0, query.TopK);
        var nResults = Math.Min(Math.Max(1, overFetch), available);
        var clauses = new List<Dictionary<string, object?>>();
        if (query.Filters is not null)
        {
            foreach (var pair in query.Filters)
            {
                clauses.Add(new Dictionary<string, object?> { [pair.Key] = pair.Value });
            }
        }
        if (query.SourceId is not null)
        {
            clauses.Add(new Dictionary<string, object?> { [PayloadSource] = query.SourceId });
        }
        var payload = new Dictionary<string, object?>
        {
            ["query_embeddings"] = new[] { vector },
            ["n_results"] = nResults,
            ["include"] = new[] { "documents", "metadatas", "distances" },
        };
        if (clauses.Count == 1)
        {
            payload["where"] = clauses[0];
        }
        else if (clauses.Count > 1)
        {
            payload["where"] = new Dictionary<string, object?> { ["$and"] = clauses };
        }
        var response = await RequestAsync(HttpMethod.Post, $"/api/v1/collections/{Uri.EscapeDataString(collectionId)}/query",
            payload, allowNotFound: true, cancellationToken).ConfigureAwait(false);
        if (response is null)
        {
            return [];
        }
        var ids = FirstList(response.Value, "ids");
        var documents = FirstList(response.Value, "documents");
        var metadatas = FirstList(response.Value, "metadatas");
        var distances = FirstList(response.Value, "distances");
        var hits = new List<SearchHit>();
        for (var index = 0; index < documents.Count && index < metadatas.Count && index < distances.Count; index++)
        {
            if (metadatas[index] is not JsonElement { ValueKind: JsonValueKind.Object } metadata)
            {
                continue;
            }
            var payloadMetadata = MetadataOf(metadata);
            if (!FilterSupport.AclVisible(payloadMetadata, query.Principals))
            {
                continue;
            }
            var uri = metadata.TryGetProperty(PayloadUri, out var uriElement) ? AsString(uriElement) : "";
            var distance = distances[index].ValueKind == JsonValueKind.Number ? distances[index].GetDouble() : 0.0;
            hits.Add(new SearchHit
            {
                Text = AsString(documents[index]),
                SourceUri = uri,
                Metadata = payloadMetadata,
                Score = Math.Max(-1.0, Math.Min(1.0, 1.0 - distance)),
            });
            if (hits.Count >= Math.Max(0, query.TopK))
            {
                break;
            }
        }
        _ = ids;
        return hits;
    }

    /// <inheritdoc />
    public async ValueTask<int> CountAsync(CancellationToken cancellationToken = default)
    {
        var collectionId = await EnsureCollectionAsync(cancellationToken).ConfigureAwait(false);
        var response = await RequestAsync(HttpMethod.Get,
            $"/api/v1/collections/{Uri.EscapeDataString(collectionId)}/count", null, allowNotFound: true, cancellationToken)
            .ConfigureAwait(false);
        if (response is null)
        {
            return 0;
        }
        if (response.Value.ValueKind == JsonValueKind.Number && response.Value.TryGetInt32(out var direct))
        {
            return direct;
        }
        if (response.Value.ValueKind == JsonValueKind.Object &&
            response.Value.TryGetProperty("count", out var count) && count.TryGetInt32(out var parsed))
        {
            return parsed;
        }
        return 0;
    }

    private async Task<string> EnsureCollectionAsync(CancellationToken cancellationToken)
    {
        if (_collectionId is not null)
        {
            return _collectionId;
        }
        await _collectionGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_collectionId is not null)
            {
                return _collectionId;
            }
            var existing = await RequestAsync(HttpMethod.Get,
                $"/api/v1/collections/{Uri.EscapeDataString(_collection)}", null, allowNotFound: true, cancellationToken)
                .ConfigureAwait(false);
            if (existing is not null && existing.Value.ValueKind == JsonValueKind.Object &&
                existing.Value.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String)
            {
                _collectionId = id.GetString()!;
                return _collectionId;
            }
            var created = await RequestAsync(HttpMethod.Post, "/api/v1/collections",
                new Dictionary<string, object?>
                {
                    ["name"] = _collection,
                    ["metadata"] = new Dictionary<string, object?> { ["hnsw:space"] = "cosine" },
                    ["get_or_create"] = true,
                }, allowNotFound: false, cancellationToken).ConfigureAwait(false);
            if (created is { ValueKind: JsonValueKind.Object } &&
                created.Value.TryGetProperty("id", out var createdId) && createdId.ValueKind == JsonValueKind.String)
            {
                _collectionId = createdId.GetString()!;
                return _collectionId;
            }
            throw new SourceException("Chroma create collection response did not contain an id");
        }
        finally
        {
            _collectionGate.Release();
        }
    }

    private static Dictionary<string, object?> Metadata(Chunk chunk, string sourceId, string artifactHash)
    {
        var metadata = new Dictionary<string, object?>
        {
            [PayloadUri] = chunk.SourceUri,
            [PayloadSource] = sourceId,
            [PayloadHash] = artifactHash,
            [PayloadDocumentId] = DocumentIdentity(chunk),
            [PayloadSchema] = SchemaVersion,
            [PayloadMetadata] = JsonSerializer.Serialize(chunk.Metadata, JsonDefaults.Options),
        };
        foreach (var pair in chunk.Metadata)
        {
            if (pair.Value is null)
            {
                continue;
            }
            if (pair.Value is string or bool or int or long or float or double or decimal)
            {
                metadata[pair.Key] = Convert.ToString(pair.Value, System.Globalization.CultureInfo.InvariantCulture);
            }
        }
        if (chunk.Metadata.TryGetValue("acl", out var acl) && acl is System.Collections.IEnumerable principals and not string)
        {
            metadata[PayloadAcl] = JsonSerializer.Serialize(
                principals.Cast<object?>().Select(item => Convert.ToString(item, System.Globalization.CultureInfo.InvariantCulture) ?? "").ToArray(),
                JsonDefaults.Options);
        }
        return metadata;
    }

    private static string DocumentIdentity(Chunk chunk)
    {
        if (chunk.Metadata.TryGetValue("documentId", out var declared) && declared is not null ||
            chunk.Metadata.TryGetValue("document_id", out declared) && declared is not null)
        {
            return Convert.ToString(declared, System.Globalization.CultureInfo.InvariantCulture) ?? chunk.SourceUri;
        }
        return chunk.SourceUri;
    }

    private static void ValidateMetadata(IReadOnlyDictionary<string, object?> metadata)
    {
        var reserved = metadata.Keys.Where(key => key.StartsWith("__", StringComparison.Ordinal)).OrderBy(key => key, StringComparer.Ordinal).ToArray();
        if (reserved.Length > 0)
        {
            throw new ConfigException($"metadata keys starting with '__' are reserved for the engine: {string.Join(", ", reserved)}");
        }
    }

    private static Dictionary<string, object?> MetadataOf(JsonElement metadata)
    {
        if (!metadata.TryGetProperty(PayloadMetadata, out var raw) || raw.ValueKind != JsonValueKind.String)
        {
            return new Dictionary<string, object?>(StringComparer.Ordinal);
        }
        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, object?>>(raw.GetString() ?? "", JsonDefaults.Options)
                   ?? new Dictionary<string, object?>(StringComparer.Ordinal);
        }
        catch (JsonException)
        {
            return new Dictionary<string, object?>(StringComparer.Ordinal);
        }
    }

    private static List<object?> ReadArray(JsonElement root, string key)
    {
        if (!root.TryGetProperty(key, out var value) || value.ValueKind != JsonValueKind.Array)
        {
            return [];
        }
        return value.EnumerateArray().Select(item => (object?)item.Clone()).ToList();
    }

    private static List<JsonElement> FirstList(JsonElement root, string key)
    {
        if (!root.TryGetProperty(key, out var value) || value.ValueKind != JsonValueKind.Array)
        {
            return [];
        }
        if (value.GetArrayLength() == 0)
        {
            return [];
        }
        var first = value[0];
        if (first.ValueKind == JsonValueKind.Array)
        {
            return first.EnumerateArray().Select(item => item.Clone()).ToList();
        }
        return value.EnumerateArray().Select(item => item.Clone()).ToList();
    }

    private static string AsString(JsonElement value) =>
        value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : value.ValueKind == JsonValueKind.Null ? "" : value.GetRawText();

    private static string AsString(object? value) =>
        value is JsonElement element ? AsString(element) : value is null ? "" : value.ToString() ?? "";

    private async Task<JsonElement?> RequestAsync(HttpMethod method, string path, object? payload, bool allowNotFound,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, _url + path);
        if (payload is not null)
        {
            request.Content = new StringContent(JsonSerializer.Serialize(payload, JsonDefaults.Options), Encoding.UTF8, "application/json");
        }
        HttpResponseMessage response;
        try
        {
            response = await _client.SendAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            throw new SourceException($"Chroma {method} {path} failed: {ex.Message}", ex);
        }
        using (response)
        {
            if (response.StatusCode == HttpStatusCode.NotFound && allowNotFound)
            {
                return null;
            }
            if (!response.IsSuccessStatusCode)
            {
                throw new SourceException($"Chroma {method} {path} returned {(int)response.StatusCode}");
            }
            var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            if (stream.Length == 0)
            {
                return JsonDocument.Parse("{}").RootElement.Clone();
            }
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
            return document.RootElement.Clone();
        }
    }
}
