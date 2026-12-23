using System.Net;
using System.Text;
using System.Text.Json;
using Reactifact.Knowledge;

namespace Reactifact.Tests;

public class KnowledgeRemoteIndexTests
{
    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, string, HttpResponseMessage> _respond;
        public StubHandler(Func<HttpRequestMessage, string, HttpResponseMessage> respond) => _respond = respond;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            return _respond(request, body);
        }
    }

    private static HttpResponseMessage Json(object? payload, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status)
        {
            Content = new StringContent(JsonSerializer.Serialize(payload, JsonDefaults.Options), Encoding.UTF8, "application/json"),
        };

    private static async Task<string> BodyAsync(HttpRequestMessage request, string body) => body;

    [Fact]
    public async Task Qdrant_Index_Upserts_Searches_Keyword_Reconciles_And_Counts()
    {
        var created = false;
        var points = new Dictionary<string, JsonElement>();
        var handler = new StubHandler((request, body) =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (request.Method == HttpMethod.Get && path == "/collections/kb")
            {
                if (!created)
                {
                    return Json(new { error = "not found" }, HttpStatusCode.NotFound);
                }
                return Json(new { result = new { config = new { @params = new { vectors = new { size = 2 } } }, points_count = points.Count } });
            }
            if (request.Method == HttpMethod.Put && path == "/collections/kb")
            {
                created = true;
                return Json(new { result = true, status = "ok" });
            }
            if (request.Method == HttpMethod.Put && path == "/collections/kb/points")
            {
                using var doc = JsonDocument.Parse(body);
                foreach (var point in doc.RootElement.GetProperty("points").EnumerateArray())
                {
                    points[point.GetProperty("id").GetString()!] = point.Clone();
                }
                return Json(new { result = new { status = "completed" }, status = "ok" });
            }
            if (request.Method == HttpMethod.Put && path == "/collections/kb/index")
            {
                return Json(new { result = true, status = "ok" });
            }
            if (request.Method == HttpMethod.Post && path == "/collections/kb/points/search")
            {
                using var doc = JsonDocument.Parse(body);
                var queryVector = doc.RootElement.GetProperty("vector").EnumerateArray().Select(x => (float)x.GetDouble()).ToArray();
                var filter = doc.RootElement.TryGetProperty("filter", out var filterElement) ? filterElement : default;
                var results = new List<object?>();
                foreach (var point in points.Values)
                {
                    var payload = point.GetProperty("payload");
                    if (!MatchesQdrantFilter(payload, filter))
                    {
                        continue;
                    }
                    var vector = point.GetProperty("vector").EnumerateArray().Select(x => (float)x.GetDouble()).ToArray();
                    var score = queryVector.Zip(vector, (a, b) => a * b).Sum();
                    results.Add(new { id = point.GetProperty("id").GetString(), score, payload });
                }
                return Json(new { result = results.OrderByDescending(item => item!.GetType().GetProperty("score")!.GetValue(item)).Take(doc.RootElement.GetProperty("limit").GetInt32()).ToArray(), status = "ok" });
            }
            if (request.Method == HttpMethod.Post && path == "/collections/kb/points/scroll")
            {
                using var doc = JsonDocument.Parse(body);
                var filter = doc.RootElement.TryGetProperty("filter", out var filterElement) ? filterElement : default;
                var list = points.Values
                    .Where(point => MatchesQdrantFilter(point.GetProperty("payload"), filter))
                    .Select(point => new { id = point.GetProperty("id").GetString(), payload = point.GetProperty("payload") })
                    .ToArray();
                return Json(new { result = new { points = list, next_page_offset = (string?)null }, status = "ok" });
            }
            if (request.Method == HttpMethod.Post && path == "/collections/kb/points/delete")
            {
                using var doc = JsonDocument.Parse(body);
                foreach (var id in doc.RootElement.GetProperty("points").EnumerateArray())
                {
                    points.Remove(id.GetString()!);
                }
                return Json(new { result = true, status = "ok" });
            }
            return Json(new { error = "unknown" }, HttpStatusCode.NotFound);
        });
        using var client = new HttpClient(handler);
        using var index = new QdrantIndex("https://qdrant.test", "kb", dimensions: 2, apiToken: "secret", client: client);
        var a = new Chunk
        {
            Text = "refund alpha policy",
            SourceUri = "a.md",
            Metadata = new Dictionary<string, object?> { ["team"] = "eng", ["acl"] = new[] { "eng" }, ["chunk_index"] = 0 },
        };
        var b = new Chunk
        {
            Text = "install beta guide",
            SourceUri = "b.md",
            Metadata = new Dictionary<string, object?> { ["team"] = "ops", ["chunk_index"] = 0 },
        };
        await index.UpsertAsync(a, [1f, 0f], "src-a", "ha");
        await index.UpsertBatchAsync([(b, [0f, 1f], "hb")], "src-a");
        Assert.Equal(2, await index.CountAsync());
        var dense = await index.SearchAsync([1f, 0f], new IndexQuery
        {
            TopK = 5,
            Filters = new Dictionary<string, string> { ["team"] = "eng" },
        });
        Assert.Equal("a.md", Assert.Single(dense).SourceUri);
        Assert.True(dense[0].Score > 0.99);
        var hidden = await index.SearchAsync([1f, 0f], new IndexQuery { TopK = 5, Principals = ["sales"] });
        Assert.Equal("b.md", Assert.Single(hidden).SourceUri);
        var keyword = await index.KeywordSearchAsync("beta", new IndexQuery { TopK = 5 });
        Assert.Equal("b.md", Assert.Single(keyword).SourceUri);
        await index.ReconcileAsync("src-a", new Dictionary<string, string> { ["a.md"] = "ha" });
        Assert.Equal(1, await index.CountAsync());
        await Assert.ThrowsAsync<ConfigException>(() =>
            index.UpsertAsync(new Chunk { Text = "x", SourceUri = "x", Metadata = new Dictionary<string, object?> { ["__bad"] = 1 } }, [1f, 0f], "src", "h").AsTask());
        Assert.Throws<ConfigException>(() => new QdrantIndex("https://qdrant.test", "kb", dimensions: 0));
        Assert.Throws<ConfigException>(() => new QdrantIndex("https://qdrant.test", "kb", apiToken: "a", apiTokenEnv: "B"));
        Assert.Throws<ConfigException>(() => new QdrantIndex("https://qdrant.test", "kb", apiTokenEnv: "MISSING_REACTIFACT_TOKEN"));
    }

    private static bool MatchesQdrantFilter(JsonElement payload, JsonElement filter)
    {
        if (filter.ValueKind != JsonValueKind.Object)
        {
            return true;
        }
        if (filter.TryGetProperty("must", out var must))
        {
            foreach (var clause in must.EnumerateArray())
            {
                if (clause.TryGetProperty("key", out var key) && clause.TryGetProperty("match", out var match) &&
                    match.TryGetProperty("value", out var value))
                {
                    if (!payload.TryGetProperty(key.GetString()!, out var actual) || actual.GetString() != value.GetString())
                    {
                        return false;
                    }
                }
                else if (clause.TryGetProperty("should", out var should))
                {
                    var acl = payload.TryGetProperty("__acl", out var aclElement) ? aclElement.EnumerateArray().Select(x => x.GetString()).ToHashSet() : null;
                    var any = should.EnumerateArray().Any(option =>
                        option.TryGetProperty("is_empty", out _) ? acl is null || acl.Count == 0 :
                        option.TryGetProperty("match", out var match) && match.TryGetProperty("any", out var anyValues) &&
                        acl is not null && anyValues.EnumerateArray().Any(value => acl.Contains(value.GetString())));
                    if (!any)
                    {
                        return false;
                    }
                }
            }
        }
        if (filter.TryGetProperty("should", out var shouldText))
        {
            var text = payload.TryGetProperty("__text", out var textElement) ? textElement.GetString() ?? "" : "";
            if (!shouldText.EnumerateArray().Any(option =>
                    option.TryGetProperty("match", out var match) && match.TryGetProperty("text", out var token) &&
                    text.Contains(token.GetString()!, StringComparison.OrdinalIgnoreCase)))
            {
                return false;
            }
        }
        return true;
    }

    [Fact]
    public async Task Chroma_Index_Upserts_Searches_Reconciles_And_Counts()
    {
        var created = false;
        var documents = new Dictionary<string, (string Text, double[] Vector, Dictionary<string, object?> Metadata)>();
        var handler = new StubHandler((request, body) =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (request.Method == HttpMethod.Get && path == "/api/v1/collections/kb")
            {
                return created ? Json(new { id = "col-1", name = "kb" }) : Json(new { error = "missing" }, HttpStatusCode.NotFound);
            }
            if (request.Method == HttpMethod.Post && path == "/api/v1/collections")
            {
                created = true;
                return Json(new { id = "col-1", name = "kb" });
            }
            if (request.Method == HttpMethod.Post && path.EndsWith("/upsert", StringComparison.Ordinal))
            {
                using var doc = JsonDocument.Parse(body);
                var ids = doc.RootElement.GetProperty("ids").EnumerateArray().Select(x => x.GetString()!).ToArray();
                var embeddings = doc.RootElement.GetProperty("embeddings").EnumerateArray().Select(x => x.EnumerateArray().Select(y => y.GetDouble()).ToArray()).ToArray();
                var docs = doc.RootElement.GetProperty("documents").EnumerateArray().Select(x => x.GetString()!).ToArray();
                var metas = doc.RootElement.GetProperty("metadatas").EnumerateArray().Select(x => JsonSerializer.Deserialize<Dictionary<string, object?>>(x.GetRawText(), JsonDefaults.Options)!).ToArray();
                for (var i = 0; i < ids.Length; i++)
                {
                    documents[ids[i]] = (docs[i], embeddings[i], metas[i]);
                }
                return Json(new { ok = true });
            }
            if (request.Method == HttpMethod.Get && path.EndsWith("/count", StringComparison.Ordinal))
            {
                return Json(documents.Count);
            }
            if (request.Method == HttpMethod.Post && path.EndsWith("/get", StringComparison.Ordinal))
            {
                using var doc = JsonDocument.Parse(body);
                var where = doc.RootElement.GetProperty("where");
                var matched = documents.Where(pair => WhereMatches(pair.Value.Metadata, where)).ToArray();
                return Json(new
                {
                    ids = matched.Select(pair => pair.Key).ToArray(),
                    metadatas = matched.Select(pair => pair.Value.Metadata).ToArray(),
                });
            }
            if (request.Method == HttpMethod.Post && path.EndsWith("/delete", StringComparison.Ordinal))
            {
                using var doc = JsonDocument.Parse(body);
                foreach (var id in doc.RootElement.GetProperty("ids").EnumerateArray())
                {
                    documents.Remove(id.GetString()!);
                }
                return Json(new { ok = true });
            }
            if (request.Method == HttpMethod.Post && path.EndsWith("/query", StringComparison.Ordinal))
            {
                using var doc = JsonDocument.Parse(body);
                var vector = doc.RootElement.GetProperty("query_embeddings")[0].EnumerateArray().Select(x => x.GetDouble()).ToArray();
                var where = doc.RootElement.TryGetProperty("where", out var whereElement) ? whereElement : default;
                var n = doc.RootElement.GetProperty("n_results").GetInt32();
                var ranked = documents
                    .Where(pair => where.ValueKind == JsonValueKind.Undefined || WhereMatches(pair.Value.Metadata, where))
                    .Select(pair =>
                    {
                        var dot = vector.Zip(pair.Value.Vector, (a, b) => a * b).Sum();
                        return (pair.Key, pair.Value, Distance: 1.0 - dot);
                    })
                    .OrderBy(item => item.Distance)
                    .Take(n)
                    .ToArray();
                return Json(new
                {
                    ids = new[] { ranked.Select(item => item.Key).ToArray() },
                    documents = new[] { ranked.Select(item => item.Value.Text).ToArray() },
                    metadatas = new[] { ranked.Select(item => item.Value.Metadata).ToArray() },
                    distances = new[] { ranked.Select(item => item.Distance).ToArray() },
                });
            }
            return Json(new { error = "unknown" }, HttpStatusCode.NotFound);
        });
        using var client = new HttpClient(handler);
        using var index = new ChromaIndex("https://chroma.test", "kb", dimensions: 2, client: client);
        var a = new Chunk
        {
            Text = "refund alpha policy",
            SourceUri = "a.md",
            Metadata = new Dictionary<string, object?> { ["team"] = "eng", ["acl"] = new[] { "eng" }, ["chunk_index"] = 0 },
        };
        var b = new Chunk
        {
            Text = "install beta guide",
            SourceUri = "b.md",
            Metadata = new Dictionary<string, object?> { ["team"] = "ops", ["chunk_index"] = 0 },
        };
        await index.UpsertAsync(a, [1f, 0f], "src-a", "ha");
        await index.UpsertBatchAsync([(b, [0f, 1f], "hb")], "src-a");
        Assert.Equal(2, await index.CountAsync());
        var dense = await index.SearchAsync([1f, 0f], new IndexQuery
        {
            TopK = 5,
            Filters = new Dictionary<string, string> { ["team"] = "eng" },
        });
        Assert.Equal("a.md", Assert.Single(dense).SourceUri);
        Assert.Equal(1.0, dense[0].Score, 3);
        var hidden = await index.SearchAsync([1f, 0f], new IndexQuery { TopK = 5, Principals = ["sales"] });
        Assert.Equal("b.md", Assert.Single(hidden).SourceUri);
        await index.ReconcileAsync("src-a", new Dictionary<string, string> { ["a.md"] = "ha" });
        Assert.Equal(1, await index.CountAsync());
        await Assert.ThrowsAsync<ConfigException>(() =>
            index.UpsertAsync(new Chunk { Text = "x", SourceUri = "x" }, [1f, 0f, 0f], "src-a", "h").AsTask());
        Assert.Throws<ConfigException>(() => new ChromaIndex("https://chroma.test", "kb", dimensions: 0));
    }

    private static bool WhereMatches(Dictionary<string, object?> metadata, JsonElement where)
    {
        if (where.ValueKind != JsonValueKind.Object)
        {
            return true;
        }
        if (where.TryGetProperty("$and", out var and))
        {
            return and.EnumerateArray().All(clause => WhereMatches(metadata, clause));
        }
        foreach (var property in where.EnumerateObject())
        {
            if (!metadata.TryGetValue(property.Name, out var value))
            {
                return false;
            }
            var text = value is JsonElement element ? element.GetString() ?? element.GetRawText() : Convert.ToString(value);
            if (text != property.Value.GetString())
            {
                return false;
            }
        }
        return true;
    }
}
