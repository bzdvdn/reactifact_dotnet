using System.Text;
using Reactifact.Knowledge;

namespace Reactifact.Tests;

public class KnowledgeCoreTests
{
    private static KnowledgePipeline Pipeline(
        IConnector connector,
        MemoryIndex? index = null,
        IDocStore? store = null,
        int dimensions = 64,
        IKnowledgeEmbedder? embedder = null) =>
        new(connector,
            embedder ?? new HashEmbedder(dimensions),
            index: index ?? new MemoryIndex(),
            documentConcurrency: 1);

    [Fact]
    public async Task Pipeline_Ingests_Hybrid_Queries_And_Returns_Stable_Hits()
    {
        var connector = InMemoryConnector.FromText(new Dictionary<string, string>
        {
            ["guide.md"] = "# Install\n\nRun pip install reactifact.\n\n# Refunds\n\nRefunds within 30 days.",
        });
        var index = new MemoryIndex();
        var pipeline = Pipeline(connector, index);
        var report = await pipeline.RunAsync();
        Assert.Equal(IngestStatus.Ok, report.Status);
        Assert.Equal("memory", report.SourceId);
        Assert.Equal(1, report.DocumentsIngested);
        Assert.Equal(2, report.ChunksIndexed);
        Assert.Equal(2, await index.CountAsync());

        var hits = await pipeline.QueryAsync("refunds", topK: 2, hybrid: true);
        Assert.NotEmpty(hits);
        Assert.All(hits, hit => Assert.Equal("rrf", hit.ScoreKind));
        Assert.All(hits, hit => Assert.NotNull(hit.DenseRank));
        Assert.Contains(hits, hit => hit.KeywordRank is not null);
        Assert.Equal("guide.md", hits[0].SourceUri);
        Assert.NotEqual(Guid.Empty, hits[0].ChunkId);
        Assert.Equal("Refunds", hits[0].Metadata["heading"]);
        var byVector = await pipeline.QueryAsync("refund", topK: 2);
        Assert.All(byVector, hit => Assert.Equal("dense", hit.ScoreKind));
        await Assert.ThrowsAsync<ConfigException>(() =>
            pipeline.QueryAsync("refund", hybrid: true, minScore: 0.1).AsTask());
    }

    [Fact]
    public async Task Incremental_Run_Skips_Unchanged_And_Reconciles_Removed_Documents()
    {
        var directory = Path.Combine(Path.GetTempPath(), "reactifact-kn-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var statePath = Path.Combine(directory, "state.json");
            var docs = new Dictionary<string, string>
            {
                ["a.md"] = "# A\n\nalpha",
                ["b.md"] = "# B\n\nbeta",
            };
            var index = new MemoryIndex();
            var first = Pipeline(InMemoryConnector.FromText(docs), index);
            var firstReport = await first.RunAsync(incremental: true, statePath: statePath);
            Assert.Equal(2, firstReport.DocumentsChanged);
            Assert.Equal(0, firstReport.DocumentsSkipped);
            Assert.Equal(2, await index.CountAsync());

            var second = Pipeline(InMemoryConnector.FromText(docs), index);
            var secondReport = await second.RunAsync(incremental: true, statePath: statePath);
            Assert.Equal(0, secondReport.DocumentsChanged);
            Assert.Equal(2, secondReport.DocumentsSkipped);
            Assert.Equal(0, secondReport.ChunksIndexed);
            Assert.Equal(2, await index.CountAsync());

            var updated = new Dictionary<string, string>
            {
                ["a.md"] = "# A\n\nalpha changed",
            };
            var third = Pipeline(InMemoryConnector.FromText(updated), index);
            var thirdReport = await third.RunAsync(incremental: true, statePath: statePath);
            Assert.Equal(1, thirdReport.DocumentsChanged);
            Assert.Equal(1, thirdReport.DocumentsDeleted);
            Assert.Equal(1, await index.CountAsync());
            var hits = await third.QueryAsync("alpha changed", topK: 3);
            Assert.Equal("a.md", Assert.Single(hits).SourceUri);
            var store = new JsonDocStore(statePath);
            Assert.Equal(3, store.Runs("memory").Count);
            Assert.True(store.LastRun("memory")!.Ok);
            Assert.Single(store.Sources());
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task Collect_Errors_Isolates_Bad_Documents_And_FailFast_Throws()
    {
        var docs = new Dictionary<string, string>
        {
            ["bad.json"] = "{not-json",
            ["good.md"] = "# Good\n\nuseful content",
        };
        var index = new MemoryIndex();
        var collecting = Pipeline(InMemoryConnector.FromText(docs),
            index: index);
        var report = await collecting.RunAsync(onError: DocumentErrorMode.Collect);
        Assert.Equal(IngestStatus.Partial, report.Status);
        Assert.Equal(1, report.DocumentsFailed);
        Assert.Equal("bad.json", Assert.Single(report.Failures).Uri);
        Assert.Equal("good.md", Assert.Single((await index.SearchAsync(
            await new HashEmbedder(64).EmbedAsync(new Chunk { Text = "useful" }),
            new IndexQuery { TopK = 5 }))).SourceUri);

        var failing = Pipeline(InMemoryConnector.FromText(docs), index: new MemoryIndex());
        await Assert.ThrowsAsync<PipelineException>(() => failing.RunAsync().AsTask());
    }

    [Fact]
    public async Task Extractors_Produce_Heading_Anchored_Sections()
    {
        var markdown = await new MarkdownExtractor().ExtractAsync(
            RawDocument.FromText("d", "doc.md", "# One\n\nbody\n\n## Two\n\nmore"));
        Assert.Equal("One", markdown.Title);
        Assert.Equal(2, markdown.Sections.Count);
        Assert.Equal("Two", markdown.Sections[1].Heading);
        Assert.Equal("more", markdown.Sections[1].Body);

        var html = await new HtmlExtractor().ExtractAsync(new RawDocument
        {
            Uri = "page.html",
            ContentType = "text/html",
            Data = Encoding.UTF8.GetBytes("<p>lead</p><h1>Title</h1><p>hello <b>world</b></p>"),
        });
        Assert.Contains(html.Sections, section => section.Heading == "Title" && section.Body.Contains("hello world"));

        var csv = await new CsvExtractor(2).ExtractAsync(new RawDocument
        {
            Uri = "data.csv",
            ContentType = "text/csv",
            Data = Encoding.UTF8.GetBytes("name,value\na,1\nb,2\nc,3"),
        });
        Assert.Equal(2, csv.Sections.Count);
        Assert.Contains("rows 1-2", csv.Sections[0].Heading);
        Assert.Contains("| a | 1 |", csv.Sections[0].Body);

        var json = await new JsonExtractor().ExtractAsync(new RawDocument
        {
            Uri = "data.json",
            ContentType = "application/json",
            Data = Encoding.UTF8.GetBytes("{\"first\":{\"x\":1},\"second\":\"two\"}"),
        });
        Assert.Equal(2, json.Sections.Count);
        Assert.Equal("second", json.Sections[1].Heading);

        var xml = await new XmlExtractor().ExtractAsync(new RawDocument
        {
            Uri = "catalog.xml",
            ContentType = "application/xml",
            Data = Encoding.UTF8.GetBytes("<catalog><item id=\"1\">hello</item><item>world</item></catalog>"),
        });
        Assert.Equal(2, xml.Sections.Count);
        Assert.Contains("catalog/item@id: 1", xml.Sections[0].Body);
    }

    [Fact]
    public async Task Chunkers_Respect_Budgets_And_Repeat_Section_Headings()
    {
        var document = new Document
        {
            Uri = "doc.md",
            Title = "Doc",
            Sections =
            [
                new Section("Long", string.Join("\n\n", Enumerable.Repeat("word words words words", 60))),
            ],
        };
        var sections = await new SectionsChunker(maxTokens: 30, overlap: 5).ChunkAsync(document);
        Assert.True(sections.Count > 1);
        Assert.StartsWith("# Long", sections[1].Text);
        Assert.Contains(sections[0].Metadata, pair => pair.Key == "chunk_index");
        var size = await new SizeChunker(maxChars: 100, overlapChars: 20).ChunkAsync(document);
        Assert.True(size.Count > 1);
        Assert.All(size, chunk => Assert.True(chunk.Text.Length <= 100));
        var auto = await new AutoChunker(maxTokens: 30, overlap: 5).ChunkAsync(document);
        Assert.True(auto.Count > 1);
    }

    [Fact]
    public async Task FilesystemConnector_Lists_And_Fetches_Visible_Files()
    {
        var directory = Path.Combine(Path.GetTempPath(), "reactifact-fs-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            await File.WriteAllTextAsync(Path.Combine(directory, "a.md"), "# A\n\ncontent");
            await File.WriteAllTextAsync(Path.Combine(directory, ".hidden.md"), "# Hidden");
            await File.WriteAllTextAsync(Path.Combine(directory, "skip.bin"), "binary");
            var connector = new FilesystemConnector(directory, extensions: [".md", ".txt"]);
            var metas = await connector.ListDocumentsAsync();
            var meta = Assert.Single(metas);
            Assert.Equal("a.md", meta.Uri);
            Assert.Equal(64, meta.Fingerprint.Length);
            var fetched = await connector.FetchAsync();
            Assert.Contains("content", Encoding.UTF8.GetString(fetched[0].Data));

            var missing = new FilesystemConnector(Path.Combine(directory, "missing"));
            await Assert.ThrowsAsync<SourceException>(() => missing.FetchAsync().AsTask());
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task Query_Caps_Per_Document_Applies_Mmr_And_Rerank()
    {
        var docs = new Dictionary<string, string>
        {
            ["a.md"] = "# A\n\nalpha one\n\n# A2\n\nalpha two\n\n# A3\n\nalpha three",
            ["b.md"] = "# B\n\nbeta install guide",
        };
        var index = new MemoryIndex();
        var pipeline = Pipeline(InMemoryConnector.FromText(docs), index);
        await pipeline.RunAsync();
        var capped = await pipeline.QueryAsync("alpha", topK: 10, maxPerDocument: 1);
        Assert.All(capped.GroupBy(hit => hit.SourceUri), group => Assert.Single(group));
        var diverse = await pipeline.QueryAsync("alpha", topK: 2, mmr: new MMR(0.5));
        Assert.Equal(2, diverse.Count);
        var reranked = await pipeline.QueryAsync("alpha", topK: 2,
            rerank: (_, hits, topK, _) => ValueTask.FromResult<IReadOnlyList<SearchHit>>(
                hits.Reverse().Take(topK).ToArray()));
        Assert.Equal(1, reranked[0].RerankRank);
        Assert.Equal(capped.Count, capped.Count);
        Assert.Throws<ConfigException>(() => new MMR(2.0));
    }

    [Fact]
    public async Task CachingEmbedder_And_ProviderEmbedder_Guard_Dimensions()
    {
        var fake = new FixedEmbedder([1f, 0f]);
        var provider = new ProviderEmbedder(fake, dimensions: 2);
        var caching = new CachingEmbedder(provider);
        var chunk = new Chunk { Text = "hello", SourceUri = "x" };
        var first = await caching.EmbedAsync(chunk);
        var second = await caching.EmbedAsync(chunk);
        Assert.Equal(first, second);
        Assert.Equal(1, caching.CacheMisses);
        Assert.Equal(1, caching.CacheHits);
        Assert.Equal("FixedEmbedder:dimensions=2", caching.Signature);

        var wrong = new ProviderEmbedder(new FixedEmbedder([1f, 0f, 0f]), dimensions: 2);
        await Assert.ThrowsAsync<ConfigException>(() => wrong.EmbedAsync(chunk).AsTask());
    }

    [Fact]
    public async Task LlmReranker_Reorders_And_Fails_Soft()
    {
        var hits = new List<SearchHit>
        {
            new() { Text = "first", SourceUri = "a" },
            new() { Text = "second", SourceUri = "b" },
        };
        var provider = new Reactifact.AI.FakeLLMProvider("{\"order\":[2,1]}");
        var rerank = LlmReranker.Create(provider);
        var ranked = await rerank("q", hits, 2);
        Assert.Equal(["b", "a"], ranked.Select(hit => hit.SourceUri).ToArray());

        var bad = new Reactifact.AI.FakeLLMProvider("{\"order\":[1,1]}", "not json");
        var errors = new List<Exception>();
        var soft = LlmReranker.Create(bad, onError: errors.Add);
        var fallback = await soft("q", hits, 2);
        Assert.Equal(["a", "b"], fallback.Select(hit => hit.SourceUri).ToArray());
        Assert.Single(errors);
    }

    private sealed class FixedEmbedder(IReadOnlyList<float> vector) : Reactifact.AI.IEmbedder
    {
        public ValueTask<Reactifact.AI.EmbeddingResponse> EmbedAsync(
            Reactifact.AI.EmbeddingRequest request,
            CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(new Reactifact.AI.EmbeddingResponse
            {
                Vectors = request.Inputs.Select(_ => vector.ToArray()).ToArray(),
            });
    }
}
