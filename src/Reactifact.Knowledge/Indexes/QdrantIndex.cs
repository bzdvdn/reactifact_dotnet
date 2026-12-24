using System.Net;
using System.Text;
using System.Text.Json;

namespace Reactifact.Knowledge;

/// <summary>Qdrant REST index: creates the collection on demand, upserts points and searches server-side.</summary>
public sealed class QdrantIndex : IIndexer, IKeywordIndexer, IBatchIndexer, ICountableIndex, IDisposable
{
    private const int UpsertBatchSize = 100;
    private const int ScrollLimit = 100;
    private const string PayloadText = "__text";
    private const string PayloadUri = "__uri";
    private const string PayloadSource = "__source";
    private const string PayloadHash = "__hash";
    private const string PayloadDocumentId = "__document_id";
    private const string PayloadAcl = "__acl";
    private const string PayloadSchema = "__schema";
    private const int SchemaVersion = 1;
    private readonly string _url;
    private readonly string _collection;
    private readonly string? _apiToken;
    private readonly int _retries;
    private readonly TimeSpan _retryBackoff;
    private readonly HttpClient _client;
    private readonly bool _ownsClient;
    private readonly OutboundHttpPolicy _httpPolicy;
    private int _dimensions;

    /// <summary>Creates a Qdrant HTTP index.</summary>
    public QdrantIndex(
        string url,
        string collection,
        int? dimensions = null,
        string? apiToken = null,
        string? apiTokenEnv = null,
        int retries = 3,
        TimeSpan? retryBackoff = null,
        TimeSpan? timeout = null,
        HttpClient? client = null,
        OutboundHttpPolicy? httpPolicy = null)
    {
        _httpPolicy = httpPolicy ?? OutboundHttpPolicy.Default;
        ArgumentException.ThrowIfNullOrWhiteSpace(url);
        ArgumentException.ThrowIfNullOrWhiteSpace(collection);
        if (dimensions is < 1)
        {
            throw new ConfigException("dimensions must be >= 1");
        }
        if (apiToken is not null && apiTokenEnv is not null)
        {
            throw new ConfigException("provide either apiToken or apiTokenEnv, not both");
        }
        if (apiTokenEnv is not null)
        {
            apiToken = Environment.GetEnvironmentVariable(apiTokenEnv);
            if (string.IsNullOrWhiteSpace(apiToken))
            {
                throw new ConfigException($"environment variable '{apiTokenEnv}' is not set");
            }
        }
        _url = url.TrimEnd('/');
        OutboundHttpGuard.ValidateUri(_url, _httpPolicy, nameof(url));
        _collection = collection;
        _apiToken = apiToken;
        _retries = Math.Max(0, retries);
        _retryBackoff = retryBackoff ?? TimeSpan.FromSeconds(1);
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
    public string Signature => $"qdrant:{_collection}:{_url}";

    /// <summary>Disposes the owned HTTP client.</summary>
    public void Dispose()
    {
        if (_ownsClient)
        {
            _client.Dispose();
        }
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
        foreach (var (chunk, _, _) in items)
        {
            ValidateMetadata(chunk.Metadata);
        }
        var expected = _dimensions == 0 ? items[0].Vector.Count : _dimensions;
        await EnsureCollectionAsync(expected, cancellationToken).ConfigureAwait(false);
        foreach (var (_, vector, _) in items)
        {
            VectorMath.CheckDimensions(_dimensions, vector, "qdrant");
        }
        var points = items.Select(item => Point(item.Chunk, item.Vector, sourceId, item.ArtifactHash)).ToArray();
        for (var start = 0; start < points.Length; start += UpsertBatchSize)
        {
            var batch = points.Skip(start).Take(UpsertBatchSize).ToArray();
            await RequestAsync(HttpMethod.Put,
                $"/collections/{Uri.EscapeDataString(_collection)}/points?wait=true",
                new Dictionary<string, object?> { ["points"] = batch }, allowNotFound: false, cancellationToken)
                .ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public async ValueTask ReconcileAsync(string sourceId, IReadOnlyDictionary<string, string> current,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceId);
        ArgumentNullException.ThrowIfNull(current);
        var filter = new Dictionary<string, object?>
        {
            ["must"] = new object[]
            {
                new Dictionary<string, object?> { ["key"] = PayloadSource, ["match"] = new Dictionary<string, object?> { ["value"] = sourceId } },
            },
        };
        var staleIds = new List<object?>();
        object? offset = null;
        while (true)
        {
            var scroll = new Dictionary<string, object?>
            {
                ["filter"] = filter,
                ["limit"] = ScrollLimit,
                ["with_payload"] = true,
            };
            if (offset is not null)
            {
                scroll["offset"] = offset;
            }
            var page = await RequestAsync(HttpMethod.Post,
                $"/collections/{Uri.EscapeDataString(_collection)}/points/scroll", scroll, allowNotFound: true,
                cancellationToken).ConfigureAwait(false);
            if (page is null)
            {
                break;
            }
            EnsureResult(page.Value);
            var result = page.Value.GetProperty("result");
            var any = false;
            if (result.TryGetProperty("points", out var points) && points.ValueKind == JsonValueKind.Array)
            {
                foreach (var point in points.EnumerateArray())
                {
                    any = true;
                    var payload = point.TryGetProperty("payload", out var payloadElement) ? payloadElement : default;
                    var uri = PayloadString(payload, PayloadUri);
                    var hash = PayloadString(payload, PayloadHash);
                    if (!current.TryGetValue(uri, out var expected) || !string.Equals(expected, hash, StringComparison.Ordinal))
                    {
                        staleIds.Add(point.TryGetProperty("id", out var id) ? JsonSerializer.Deserialize<object>(id.GetRawText(), JsonDefaults.Options) : null);
                    }
                }
            }
            offset = result.TryGetProperty("next_page_offset", out var next) && next.ValueKind is not JsonValueKind.Null and not JsonValueKind.Undefined
                ? JsonSerializer.Deserialize<object>(next.GetRawText(), JsonDefaults.Options)
                : null;
            if (offset is null || !any)
            {
                break;
            }
        }
        if (staleIds.Count > 0)
        {
            await RequestAsync(HttpMethod.Post,
                $"/collections/{Uri.EscapeDataString(_collection)}/points/delete",
                new Dictionary<string, object?> { ["points"] = staleIds }, allowNotFound: true, cancellationToken)
                .ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<SearchHit>> SearchAsync(IReadOnlyList<float> vector, IndexQuery? query = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(vector);
        query ??= new IndexQuery();
        if (_dimensions == 0)
        {
            var info = await CollectionInfoAsync(cancellationToken).ConfigureAwait(false);
            if (info is not null)
            {
                var size = VectorSize(info.Value);
                if (size is not null)
                {
                    _dimensions = size.Value;
                }
            }
        }
        VectorMath.CheckDimensions(_dimensions == 0 ? null : _dimensions, vector, "qdrant");
        var payload = new Dictionary<string, object?>
        {
            ["vector"] = vector,
            ["limit"] = Math.Max(0, query.TopK),
            ["with_payload"] = true,
        };
        var filter = BuildFilter(query);
        if (filter is not null)
        {
            payload["filter"] = filter;
        }
        var response = await RequestAsync(HttpMethod.Post,
            $"/collections/{Uri.EscapeDataString(_collection)}/points/search", payload, allowNotFound: true,
            cancellationToken).ConfigureAwait(false);
        if (response is null)
        {
            return [];
        }
        EnsureResult(response.Value);
        if (!response.Value.TryGetProperty("result", out var result) || result.ValueKind != JsonValueKind.Array)
        {
            return [];
        }
        return result.EnumerateArray().Select(HitFrom).ToArray();
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<SearchHit>> KeywordSearchAsync(string text, IndexQuery? query = null,
        CancellationToken cancellationToken = default)
    {
        query ??= new IndexQuery();
        var tokens = KeywordSearch.Tokenize(text);
        if (tokens.Count == 0)
        {
            return [];
        }
        await EnsureTextIndexAsync(cancellationToken).ConfigureAwait(false);
        var must = BuildMustClauses(query);
        var filter = new Dictionary<string, object?>
        {
            ["should"] = tokens.Distinct(StringComparer.Ordinal)
                .Select(token => (object?)new Dictionary<string, object?>
                {
                    ["key"] = PayloadText,
                    ["match"] = new Dictionary<string, object?> { ["text"] = token },
                }).ToArray(),
        };
        if (must.Count > 0)
        {
            filter["must"] = must;
        }
        var limit = Math.Min(Math.Max(query.TopK * 20, 50), 500);
        var response = await RequestAsync(HttpMethod.Post,
            $"/collections/{Uri.EscapeDataString(_collection)}/points/scroll",
            new Dictionary<string, object?>
            {
                ["filter"] = filter,
                ["limit"] = limit,
                ["with_payload"] = true,
            }, allowNotFound: true, cancellationToken).ConfigureAwait(false);
        if (response is null)
        {
            return [];
        }
        EnsureResult(response.Value);
        if (!response.Value.TryGetProperty("result", out var result) ||
            !result.TryGetProperty("points", out var points) || points.ValueKind != JsonValueKind.Array ||
            points.GetArrayLength() == 0)
        {
            return [];
        }
        var candidates = points.EnumerateArray().Select(point => new
        {
            Payload = point.TryGetProperty("payload", out var payload) ? payload : default,
            Text = PayloadString(point.TryGetProperty("payload", out var p) ? p : default, PayloadText),
        }).ToArray();
        var scores = KeywordSearch.Bm25Scores(tokens, candidates.Select(item => KeywordSearch.Tokenize(item.Text)).ToArray());
        return candidates.Select((item, index) => HitFromPayload(item.Payload, scores[index]))
            .OrderByDescending(hit => hit.Score)
            .Take(Math.Max(0, query.TopK))
            .ToArray();
    }

    /// <inheritdoc />
    public async ValueTask<int> CountAsync(CancellationToken cancellationToken = default)
    {
        var response = await RequestAsync(HttpMethod.Get,
            $"/collections/{Uri.EscapeDataString(_collection)}", null, allowNotFound: true, cancellationToken)
            .ConfigureAwait(false);
        if (response is null)
        {
            return 0;
        }
        var result = response.Value.TryGetProperty("result", out var value) ? value : default;
        return result.ValueKind == JsonValueKind.Object &&
               result.TryGetProperty("points_count", out var count) && count.TryGetInt32(out var parsed)
            ? parsed
            : 0;
    }

    private async Task EnsureCollectionAsync(int dimensions, CancellationToken cancellationToken)
    {
        var info = await CollectionInfoAsync(cancellationToken).ConfigureAwait(false);
        if (info is null)
        {
            await RequestAsync(HttpMethod.Put,
                $"/collections/{Uri.EscapeDataString(_collection)}",
                new Dictionary<string, object?>
                {
                    ["vectors"] = new Dictionary<string, object?> { ["size"] = dimensions, ["distance"] = "Cosine" },
                }, allowNotFound: false, cancellationToken).ConfigureAwait(false);
            _dimensions = dimensions;
            return;
        }
        var size = VectorSize(info.Value);
        if (size is not null && size != dimensions)
        {
            throw new ConfigException($"qdrant collection '{_collection}' is {size}-dimensional, but expected {dimensions}");
        }
        _dimensions = size ?? dimensions;
    }

    private async Task<JsonElement?> CollectionInfoAsync(CancellationToken cancellationToken)
    {
        var response = await RequestAsync(HttpMethod.Get,
            $"/collections/{Uri.EscapeDataString(_collection)}", null, allowNotFound: true, cancellationToken)
            .ConfigureAwait(false);
        if (response is null)
        {
            return null;
        }
        return response.Value.TryGetProperty("result", out var result) && result.ValueKind == JsonValueKind.Object
            ? result.Clone()
            : JsonDocument.Parse("{}").RootElement.Clone();
    }

    private static int? VectorSize(JsonElement info)
    {
        if (info.TryGetProperty("config", out var config) && config.ValueKind == JsonValueKind.Object &&
            config.TryGetProperty("params", out var parameters) && parameters.ValueKind == JsonValueKind.Object &&
            parameters.TryGetProperty("vectors", out var vectors) && vectors.ValueKind == JsonValueKind.Object &&
            vectors.TryGetProperty("size", out var size) && size.TryGetInt32(out var parsed))
        {
            return parsed;
        }
        return null;
    }

    private async Task EnsureTextIndexAsync(CancellationToken cancellationToken)
    {
        try
        {
            await RequestAsync(HttpMethod.Put,
                $"/collections/{Uri.EscapeDataString(_collection)}/index",
                new Dictionary<string, object?>
                {
                    ["field_name"] = PayloadText,
                    ["field_schema"] = new Dictionary<string, object?>
                    {
                        ["type"] = "text",
                        ["tokenizer"] = "word",
                        ["lowercase"] = true,
                    },
                }, allowNotFound: true, cancellationToken).ConfigureAwait(false);
        }
        catch (SourceException)
        {
            // Older Qdrant deployments may not support payload indexes; keyword scroll still works.
        }
    }

    private Dictionary<string, object?>? BuildFilter(IndexQuery query)
    {
        var must = BuildMustClauses(query);
        return must.Count == 0 ? null : new Dictionary<string, object?> { ["must"] = must };
    }

    private List<object?> BuildMustClauses(IndexQuery query)
    {
        var must = new List<object?>();
        if (query.Filters is not null)
        {
            foreach (var pair in query.Filters)
            {
                must.Add(new Dictionary<string, object?>
                {
                    ["key"] = pair.Key,
                    ["match"] = new Dictionary<string, object?> { ["value"] = pair.Value },
                });
            }
        }
        if (query.SourceId is not null)
        {
            must.Add(new Dictionary<string, object?>
            {
                ["key"] = PayloadSource,
                ["match"] = new Dictionary<string, object?> { ["value"] = query.SourceId },
            });
        }
        if (query.Principals is not null)
        {
            must.Add(new Dictionary<string, object?>
            {
                ["should"] = new object[]
                {
                    new Dictionary<string, object?> { ["is_empty"] = new Dictionary<string, object?> { ["key"] = PayloadAcl } },
                    new Dictionary<string, object?>
                    {
                        ["key"] = PayloadAcl,
                        ["match"] = new Dictionary<string, object?> { ["any"] = query.Principals },
                    },
                },
            });
        }
        return must;
    }

    private static Dictionary<string, object?> Point(Chunk chunk, IReadOnlyList<float> vector, string sourceId, string artifactHash)
    {
        var payload = new Dictionary<string, object?>
        {
            [PayloadText] = chunk.Text,
            [PayloadUri] = chunk.SourceUri,
            [PayloadSource] = sourceId,
            [PayloadHash] = artifactHash,
            [PayloadDocumentId] = DocumentIdentity(chunk),
            [PayloadSchema] = SchemaVersion,
        };
        foreach (var pair in chunk.Metadata)
        {
            payload[pair.Key] = pair.Value;
        }
        if (chunk.Metadata.TryGetValue("acl", out var acl) && acl is System.Collections.IEnumerable principals and not string)
        {
            payload[PayloadAcl] = principals.Cast<object?>().Select(item => Convert.ToString(item, System.Globalization.CultureInfo.InvariantCulture) ?? "").ToArray();
        }
        return new Dictionary<string, object?>
        {
            ["id"] = PointIds.ChunkPointId(chunk).ToString(),
            ["vector"] = vector,
            ["payload"] = payload,
        };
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

    private static SearchHit HitFrom(JsonElement item)
    {
        var payload = item.TryGetProperty("payload", out var value) ? value : default;
        var score = item.TryGetProperty("score", out var scoreValue) && scoreValue.TryGetDouble(out var parsed) ? parsed : 0.0;
        return HitFromPayload(payload, score);
    }

    private static SearchHit HitFromPayload(JsonElement payload, double score)
    {
        var metadata = new Dictionary<string, object?>(StringComparer.Ordinal);
        if (payload.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in payload.EnumerateObject())
            {
                if (!property.Name.StartsWith("__", StringComparison.Ordinal))
                {
                    metadata[property.Name] = property.Value.Clone();
                }
            }
        }
        return new SearchHit
        {
            Text = PayloadString(payload, PayloadText),
            SourceUri = PayloadString(payload, PayloadUri),
            Metadata = metadata,
            Score = score,
        };
    }

    private static string PayloadString(JsonElement payload, string key)
    {
        if (payload.ValueKind != JsonValueKind.Object || !payload.TryGetProperty(key, out var value))
        {
            return "";
        }
        return value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : value.GetRawText();
    }

    private static void EnsureResult(JsonElement root)
    {
        if (root.TryGetProperty("status", out var status) && status.ValueKind == JsonValueKind.Object &&
            status.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.String &&
            !string.IsNullOrEmpty(error.GetString()))
        {
            throw new SourceException($"qdrant error: {error.GetString()}");
        }
    }

    private async Task<JsonElement?> RequestAsync(
        HttpMethod method,
        string path,
        object? payload,
        bool allowNotFound,
        CancellationToken cancellationToken)
    {
        OutboundHttpGuard.ValidateUri(_url + path, _httpPolicy);
        var attempt = 0;
        while (true)
        {
            using var request = new HttpRequestMessage(method, _url + path);
            if (!string.IsNullOrEmpty(_apiToken))
            {
                request.Headers.TryAddWithoutValidation("api-key", _apiToken);
            }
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
                if (attempt++ < _retries)
                {
                    await Task.Delay(_retryBackoff, cancellationToken).ConfigureAwait(false);
                    continue;
                }
                throw new SourceException($"Qdrant {method} {path} failed: {ex.Message}", ex);
            }
            using (response)
            {
                if (response.StatusCode == HttpStatusCode.NotFound && allowNotFound)
                {
                    return null;
                }
                if ((int)response.StatusCode >= 500 && attempt++ < _retries)
                {
                    await Task.Delay(_retryBackoff, cancellationToken).ConfigureAwait(false);
                    continue;
                }
                if (!response.IsSuccessStatusCode)
                {
                    throw new SourceException($"Qdrant {method} {path} returned {(int)response.StatusCode}");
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
}
