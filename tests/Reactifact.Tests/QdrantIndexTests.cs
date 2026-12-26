using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Reactifact.Knowledge;

namespace Reactifact.Tests;

public class QdrantIndexTests
{
    private sealed class FakeQdrant : HttpMessageHandler
    {
        public List<(string Method, string Path)> Calls { get; } = [];
        public List<string> Bodies { get; } = [];
        public Dictionary<string, JsonElement> Points { get; } = new(StringComparer.Ordinal);
        public bool HasCollection { get; set; }
        public int? Dimensions { get; set; }
        public JsonElement? CollectionOverride { get; set; }
        public List<JsonElement> Hits { get; set; } = [];
        public List<JsonElement> ScrollPages { get; set; } = [];
        public int ScrollIndex { get; set; }
        public int UpsertCalls { get; set; }
        public List<string> DeletedIds { get; } = [];
        public int IndexStatus { get; set; } = 200;
        public int ScrollStatus { get; set; } = 200;
        public int CollectionStatus { get; set; } = 200;
        public int SearchStatus { get; set; } = 200;
        public JsonElement? CreatePayload { get; set; }
        public string LastBody => Bodies.Count == 0 ? "" : Bodies[^1];

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            var method = request.Method.Method;
            var body = request.Content is null
                ? ""
                : await request.Content.ReadAsStringAsync(cancellationToken);
            Calls.Add((method, path));
            Bodies.Add(body);
            if (method == "GET" && path == "/collections/kb")
            {
                if (CollectionStatus != 200)
                {
                    return Status(CollectionStatus);
                }
                if (!HasCollection)
                {
                    return Json(new { status = new { error = "not found" } }, HttpStatusCode.NotFound);
                }
                if (CollectionOverride is { } custom)
                {
                    return Json(new Dictionary<string, object?> { ["result"] = custom });
                }
                return Json(new Dictionary<string, object?>
                {
                    ["result"] = new Dictionary<string, object?>
                    {
                        ["config"] = new Dictionary<string, object?>
                        {
                            ["params"] = new Dictionary<string, object?>
                            {
                                ["vectors"] = new Dictionary<string, object?> { ["size"] = Dimensions ?? 0 },
                            },
                        },
                        ["points_count"] = Points.Count,
                    },
                });
            }
            if (method == "PUT" && path == "/collections/kb")
            {
                using var document = JsonDocument.Parse(body);
                CreatePayload = document.RootElement.Clone();
                Dimensions = document.RootElement.GetProperty("vectors").GetProperty("size").GetInt32();
                HasCollection = true;
                return Json(new { result = true });
            }
            if (method == "PUT" && path == "/collections/kb/points")
            {
                UpsertCalls++;
                using var document = JsonDocument.Parse(body);
                foreach (var point in document.RootElement.GetProperty("points").EnumerateArray())
                {
                    Points[point.GetProperty("id").GetString()!] = point.Clone();
                }
                return Json(new { result = true });
            }
            if (method == "PUT" && path == "/collections/kb/index")
            {
                return IndexStatus == 200 ? Json(new { result = true }) : Status(IndexStatus);
            }
            if (method == "POST" && path == "/collections/kb/points/search")
            {
                if (SearchStatus != 200)
                {
                    return Status(SearchStatus);
                }
                return Json(new Dictionary<string, object?> { ["result"] = Hits });
            }
            if (method == "POST" && path == "/collections/kb/points/scroll")
            {
                if (ScrollStatus != 200)
                {
                    return Status(ScrollStatus);
                }
                if (ScrollPages.Count == 0)
                {
                    return Json(new { result = new { points = Array.Empty<object>() } });
                }
                var page = ScrollPages[Math.Min(ScrollIndex, ScrollPages.Count - 1)];
                ScrollIndex++;
                return Json(new Dictionary<string, object?> { ["result"] = page });
            }
            if (method == "POST" && path == "/collections/kb/points/delete")
            {
                using var document = JsonDocument.Parse(body);
                DeletedIds.AddRange(document.RootElement.GetProperty("points").EnumerateArray()
                    .Select(item => item.GetString()!));
                return Json(new { result = true });
            }
            return Status(404);
        }

        private static HttpResponseMessage Json(object? payload, HttpStatusCode status = HttpStatusCode.OK)
        {
            var text = payload is JsonElement element
                ? element.GetRawText()
                : JsonSerializer.Serialize(payload, JsonDefaults.Options);
            return new HttpResponseMessage(status)
            {
                Content = new StringContent(text, Encoding.UTF8, "application/json"),
            };
        }

        private static HttpResponseMessage Status(int status) =>
            new((HttpStatusCode)status)
            {
                Content = new StringContent("{}", Encoding.UTF8, "application/json"),
            };
    }

    private sealed class ScriptedHandler : HttpMessageHandler
    {
        private readonly Queue<Func<HttpResponseMessage>> _responses = new();

        public int Calls { get; private set; }

        public ScriptedHandler(params Func<HttpResponseMessage>[] responses)
        {
            foreach (var response in responses)
            {
                _responses.Enqueue(response);
            }
        }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Calls++;
            if (_responses.Count == 0)
            {
                throw new InvalidOperationException("no scripted response");
            }
            return Task.FromResult(_responses.Dequeue()());
        }
    }

    private static HttpResponseMessage CollectionResponse(int pointsCount = 0)
    {
        var payload = new Dictionary<string, object?>
        {
            ["result"] = new Dictionary<string, object?>
            {
                ["config"] = new Dictionary<string, object?>
                {
                    ["params"] = new Dictionary<string, object?>
                    {
                        ["vectors"] = new Dictionary<string, object?> { ["size"] = 2 },
                    },
                },
                ["points_count"] = pointsCount,
            },
        };
        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(JsonSerializer.Serialize(payload, JsonDefaults.Options), Encoding.UTF8,
                "application/json"),
        };
    }

    private static HttpResponseMessage StatusResponse(int status, TimeSpan? retryAfter = null)
    {
        var response = new HttpResponseMessage((HttpStatusCode)status)
        {
            Content = new StringContent("{}", Encoding.UTF8, "application/json"),
        };
        if (retryAfter is { } delay)
        {
            response.Headers.RetryAfter = new RetryConditionHeaderValue(delay);
        }
        return response;
    }

    private static JsonElement Element(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    [Fact]
    public async Task Qdrant_Retries_Transient_Statuses_Transport_Errors_And_Honors_RetryAfter()
    {
        var handler = new ScriptedHandler(
            () => StatusResponse(408),
            () => StatusResponse(429, retryAfter: TimeSpan.Zero),
            () => StatusResponse(503),
            () => throw new HttpRequestException("connection reset"),
            () => CollectionResponse(pointsCount: 3));
        using var client = new HttpClient(handler);
        using var index = new QdrantIndex(
            "https://qdrant.test", "kb", retries: 4, retryBackoff: TimeSpan.Zero, client: client);

        Assert.Equal(3, await index.CountAsync());
        Assert.Equal(5, handler.Calls);

        var badHandler = new ScriptedHandler(() => StatusResponse(400));
        using var badClient = new HttpClient(badHandler);
        using var bad = new QdrantIndex(
            "https://qdrant.test", "kb", retries: 3, retryBackoff: TimeSpan.Zero, client: badClient);
        var badError = await Assert.ThrowsAsync<SourceException>(() => bad.CountAsync().AsTask());
        Assert.Equal(400, badError.StatusCode);
        Assert.Equal(1, badHandler.Calls);

        var exhaustedHandler = new ScriptedHandler(() => StatusResponse(503), () => StatusResponse(503));
        using var exhaustedClient = new HttpClient(exhaustedHandler);
        using var exhausted = new QdrantIndex(
            "https://qdrant.test", "kb", retries: 1, retryBackoff: TimeSpan.Zero, client: exhaustedClient);
        var exhaustedError = await Assert.ThrowsAsync<SourceException>(() => exhausted.CountAsync().AsTask());
        Assert.Equal(503, exhaustedError.StatusCode);
        Assert.Equal(2, exhaustedHandler.Calls);
    }

    [Fact]
    public async Task Qdrant_Supports_AsyncDispose_And_Tls_Options()
    {
        var directory = Path.Combine(Path.GetTempPath(), "reactifact-qdrant-tls", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var caPath = Path.Combine(directory, "ca.pem");
            using var rsa = RSA.Create(2048);
            var request = new CertificateRequest(
                "CN=reactifact-test-ca", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
            using var certificate = request.CreateSelfSigned(
                DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
            await File.WriteAllTextAsync(caPath, certificate.ExportCertificatePem());

            await using (var withCa = new QdrantIndex("https://qdrant.test", "kb", caCertificatePath: caPath))
            {
                Assert.Equal("kb", withCa.Collection);
            }
            await using (var insecure = new QdrantIndex("https://qdrant.test", "kb", verify: false))
            {
                Assert.Equal("kb", insecure.Collection);
            }
            await using (var chroma = new ChromaIndex("https://chroma.test", "kb"))
            {
                Assert.Equal("kb", chroma.Collection);
            }

            Assert.Throws<ConfigException>(() =>
                new QdrantIndex("https://qdrant.test", "kb", verify: false, caCertificatePath: caPath));
            using var injected = new HttpClient();
            Assert.Throws<ConfigException>(() =>
                new QdrantIndex("https://qdrant.test", "kb", client: injected, verify: false));
            var missing = Path.Combine(directory, "missing.pem");
            Assert.Throws<ConfigException>(() =>
                new QdrantIndex("https://qdrant.test", "kb", caCertificatePath: missing));
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    public async Task Qdrant_Batch_Upserts_Points_And_Validates_Metadata_And_Dimensions()
    {
        using var fake = new FakeQdrant();
        using var client = new HttpClient(fake);
        using var index = new QdrantIndex("https://qdrant.test", "kb", client: client);
        var chunk = new Chunk
        {
            Text = "refund policy",
            SourceUri = "docs/refunds.md",
            Metadata = new Dictionary<string, object?>
            {
                ["documentId"] = "refunds",
                ["acl"] = new[] { "alice" },
                ["tag"] = "finance",
                ["chunk_index"] = 0,
            },
        };

        await index.UpsertAsync(chunk, [1f, 0f], "docs", "hash-1");

        Assert.Equal(2, fake.Dimensions);
        Assert.Equal("Cosine", fake.CreatePayload!.Value.GetProperty("vectors").GetProperty("distance").GetString());
        var point = Assert.Single(fake.Points.Values);
        var payload = point.GetProperty("payload");
        Assert.Equal("refund policy", payload.GetProperty("__text").GetString());
        Assert.Equal("docs/refunds.md", payload.GetProperty("__uri").GetString());
        Assert.Equal("docs", payload.GetProperty("__source").GetString());
        Assert.Equal("hash-1", payload.GetProperty("__hash").GetString());
        Assert.Equal("refunds", payload.GetProperty("__document_id").GetString());
        Assert.Equal(1, payload.GetProperty("__schema").GetInt32());
        Assert.Equal("finance", payload.GetProperty("tag").GetString());
        Assert.Equal("alice", payload.GetProperty("__acl")[0].GetString());

        var callsBeforeEmpty = fake.Calls.Count;
        await index.UpsertBatchAsync([], "docs");
        Assert.Equal(callsBeforeEmpty, fake.Calls.Count);

        var items = Enumerable.Range(0, 105)
            .Select(i => (new Chunk { Text = i.ToString(), SourceUri = $"{i}.md" }, (IReadOnlyList<float>)[i, 1f], $"h{i}"))
            .ToArray();
        var upsertCallsBefore = fake.UpsertCalls;
        await index.UpsertBatchAsync(items, "docs");
        Assert.Equal(2, fake.UpsertCalls - upsertCallsBefore);
        Assert.Equal(106, fake.Points.Count);

        await Assert.ThrowsAsync<ConfigException>(() =>
            index.UpsertAsync(
                new Chunk
                {
                    Text = "x",
                    SourceUri = "x",
                    Metadata = new Dictionary<string, object?> { ["__bad"] = 1 },
                },
                [1f, 0f], "docs", "h").AsTask());
        Assert.Throws<ConfigException>(() => new QdrantIndex("https://qdrant.test", "kb", dimensions: 0));
        Assert.Throws<ConfigException>(() =>
            new QdrantIndex("https://qdrant.test", "kb", apiToken: "a", apiTokenEnv: "B"));
        Assert.Throws<ConfigException>(() =>
            new QdrantIndex("https://qdrant.test", "kb", apiTokenEnv: "MISSING_REACTIFACT_QDRANT_TOKEN"));
    }

    [Fact]
    public async Task Qdrant_Search_Builds_Filters_And_Propagates_Non_404_Errors()
    {
        using var fake = new FakeQdrant
        {
            HasCollection = true,
            Dimensions = 2,
            Hits =
            [
                Element("""
                    {
                      "score": 0.75,
                      "payload": {
                        "__text": "refund policy",
                        "__uri": "docs/refunds.md",
                        "__source": "docs",
                        "tag": "finance"
                      }
                    }
                    """),
            ],
        };
        using var client = new HttpClient(fake);
        using var index = new QdrantIndex("https://qdrant.test", "kb", dimensions: 2, client: client);

        var hits = await index.SearchAsync([1f, 0f], new IndexQuery
        {
            TopK = 3,
            Filters = new Dictionary<string, string> { ["tag"] = "finance" },
            Principals = ["alice"],
            SourceId = "docs",
        });
        var hit = Assert.Single(hits);
        Assert.Equal("refund policy", hit.Text);
        Assert.Equal("docs/refunds.md", hit.SourceUri);
        Assert.Equal("finance", hit.Metadata["tag"]?.ToString());
        Assert.Equal(0.75, hit.Score);

        using var searchBody = JsonDocument.Parse(fake.LastBody);
        var root = searchBody.RootElement;
        Assert.Equal(3, root.GetProperty("limit").GetInt32());
        var must = root.GetProperty("filter").GetProperty("must").EnumerateArray().ToArray();
        Assert.Contains(must, clause =>
            clause.GetProperty("key").GetString() == "tag" &&
            clause.GetProperty("match").GetProperty("value").GetString() == "finance");
        Assert.Contains(must, clause =>
            clause.GetProperty("key").GetString() == "__source" &&
            clause.GetProperty("match").GetProperty("value").GetString() == "docs");
        Assert.Contains(must, clause => clause.TryGetProperty("should", out _));

        fake.SearchStatus = 400;
        var searchError = await Assert.ThrowsAsync<SourceException>(() =>
            index.SearchAsync([1f, 0f]).AsTask());
        Assert.Equal(400, searchError.StatusCode);

        using var badCollectionFake = new FakeQdrant { CollectionStatus = 400 };
        using var badClient = new HttpClient(badCollectionFake);
        using var bad = new QdrantIndex("https://qdrant.test", "kb", client: badClient);
        var countError = await Assert.ThrowsAsync<SourceException>(() => bad.CountAsync().AsTask());
        Assert.Equal(400, countError.StatusCode);
        var infoError = await Assert.ThrowsAsync<SourceException>(() => bad.SearchAsync([1f, 0f]).AsTask());
        Assert.Equal(400, infoError.StatusCode);
    }

    [Fact]
    public async Task Qdrant_Learns_Dimensions_And_Tolerates_Malformed_Collection_Shapes()
    {
        using var fake = new FakeQdrant { HasCollection = true, Dimensions = 3 };
        using var client = new HttpClient(fake);
        using var index = new QdrantIndex("https://qdrant.test", "kb", client: client);
        Assert.Empty(await index.SearchAsync([1f, 0f, 0f], new IndexQuery { TopK = 2 }));
        Assert.Equal(2, fake.Calls.Count);
        Assert.Equal(("GET", "/collections/kb"), fake.Calls[0]);
        var callsBefore = fake.Calls.Count;
        Assert.Empty(await index.SearchAsync([1f, 0f, 0f], new IndexQuery { TopK = 2 }));
        var newCalls = fake.Calls.Skip(callsBefore).ToArray();
        Assert.Single(newCalls);
        Assert.Equal(("POST", "/collections/kb/points/search"), newCalls[0]);

        var shapes = new[]
        {
            """{"config":[]}""",
            """{"config":{"params":[]}}""",
            """{"config":{"params":{"vectors":[]}}}""",
            """{"config":{"params":{"vectors":{"size":"big"}}}}""",
        };
        foreach (var shape in shapes)
        {
            using var shapeFake = new FakeQdrant
            {
                HasCollection = true,
                CollectionOverride = Element(shape),
            };
            using var shapeClient = new HttpClient(shapeFake);
            using var shapeIndex = new QdrantIndex("https://qdrant.test", "kb", client: shapeClient);
            Assert.Empty(await shapeIndex.SearchAsync([1f, 0f], new IndexQuery { TopK = 1 }));
        }
    }

    [Fact]
    public async Task Qdrant_Mismatched_Collection_Dimensions_Are_Reported_Before_Writing()
    {
        using var fake = new FakeQdrant { HasCollection = true, Dimensions = 4 };
        using var client = new HttpClient(fake);
        using var index = new QdrantIndex("https://qdrant.test", "kb", dimensions: 2, client: client);

        var error = await Assert.ThrowsAsync<ConfigException>(() =>
            index.UpsertAsync(new Chunk { Text = "x", SourceUri = "x" }, [1f, 0f], "s", "h").AsTask());

        Assert.Contains("4-dimensional", error.Message);
        Assert.Equal(0, fake.UpsertCalls);
    }

    [Fact]
    public async Task Qdrant_Keyword_Search_Handles_Filters_Missing_Collection_And_Error_Paths()
    {
        using var fake = new FakeQdrant
        {
            HasCollection = true,
            Dimensions = 2,
            ScrollPages =
            [
                Element("""
                    {
                      "points": [
                        {
                          "id": "a",
                          "payload": {
                            "__text": "refund policy",
                            "__uri": "a.md",
                            "__hash": "old",
                            "tag": "finance"
                          }
                        },
                        {
                          "id": "b",
                          "payload": {
                            "__text": "refund policy",
                            "__uri": "b.md",
                            "__source": "docs"
                          }
                        }
                      ],
                      "next_page_offset": "next"
                    }
                    """),
                Element("""
                    {
                      "points": [
                        {
                          "id": "c",
                          "payload": { "__text": "nothing", "__uri": "c.md", "__hash": "h2" }
                        }
                      ]
                    }
                    """),
            ],
        };
        using var client = new HttpClient(fake);
        using var index = new QdrantIndex("https://qdrant.test", "kb", dimensions: 2, client: client);

        var callsBefore = fake.Calls.Count;
        Assert.Empty(await index.KeywordSearchAsync("  "));
        Assert.Equal(callsBefore, fake.Calls.Count);

        var hits = await index.KeywordSearchAsync("refund", new IndexQuery
        {
            TopK = 1,
            Principals = ["alice"],
            SourceId = "docs",
        });
        var hit = Assert.Single(hits);
        Assert.Equal("refund policy", hit.Text);

        using (var scrollBody = JsonDocument.Parse(fake.LastBody))
        {
            var filter = scrollBody.RootElement.GetProperty("filter");
            Assert.True(filter.TryGetProperty("should", out _));
            var must = filter.GetProperty("must").EnumerateArray().ToArray();
            Assert.Contains(must, clause =>
                clause.GetProperty("key").GetString() == "__source" &&
                clause.GetProperty("match").GetProperty("value").GetString() == "docs");
            Assert.Contains(must, clause => clause.TryGetProperty("should", out _));
        }

        fake.IndexStatus = 404;
        fake.ScrollStatus = 404;
        Assert.Empty(await index.KeywordSearchAsync("refund"));

        fake.IndexStatus = 400;
        fake.ScrollStatus = 200;
        var indexError = await Assert.ThrowsAsync<SourceException>(() =>
            index.KeywordSearchAsync("refund").AsTask());
        Assert.Equal(400, indexError.StatusCode);

        fake.IndexStatus = 200;
        fake.ScrollStatus = 400;
        var scrollError = await Assert.ThrowsAsync<SourceException>(() =>
            index.KeywordSearchAsync("refund").AsTask());
        Assert.Equal(400, scrollError.StatusCode);

        using var freshFake = new FakeQdrant();
        using var freshClient = new HttpClient(freshFake);
        using var fresh = new QdrantIndex("https://qdrant.test", "kb", client: freshClient);
        await fresh.UpsertAsync(new Chunk { Text = "x", SourceUri = "x" }, [1f, 0f], "s", "h");
        Assert.True(freshFake.HasCollection);
        freshFake.ScrollPages = [];
        await fresh.ReconcileAsync("s", new Dictionary<string, string>());
    }

    [Fact]
    public async Task Qdrant_Reconcile_Paginates_Deletes_Stale_And_Handles_Missing_Collection()
    {
        using var fake = new FakeQdrant
        {
            HasCollection = true,
            Dimensions = 2,
            ScrollPages =
            [
                Element("""
                    {
                      "points": [
                        { "id": "a", "payload": { "__uri": "a.md", "__hash": "old" } },
                        { "id": "b", "payload": { "__uri": "missing.md", "__hash": "h" } }
                      ],
                      "next_page_offset": "page-2"
                    }
                    """),
                Element("""
                    {
                      "points": [
                        { "id": "c", "payload": { "__uri": "c.md", "__hash": "h2" } }
                      ]
                    }
                    """),
            ],
        };
        using var client = new HttpClient(fake);
        using var index = new QdrantIndex("https://qdrant.test", "kb", dimensions: 2, client: client);

        await index.ReconcileAsync("docs", new Dictionary<string, string> { ["a.md"] = "new", ["c.md"] = "h2" });
        Assert.Equal(["a", "b"], fake.DeletedIds);
        Assert.Contains(fake.Calls, call => call == ("POST", "/collections/kb/points/delete"));

        fake.DeletedIds.Clear();
        fake.ScrollIndex = 0;
        fake.ScrollPages =
        [
            Element("""{"points":[{"id":"c","payload":{"__uri":"c.md","__hash":"h2"}}]}"""),
        ];
        await index.ReconcileAsync("docs", new Dictionary<string, string> { ["c.md"] = "h2" });
        Assert.Empty(fake.DeletedIds);

        fake.ScrollStatus = 404;
        await index.ReconcileAsync("docs", new Dictionary<string, string>());
    }
}
