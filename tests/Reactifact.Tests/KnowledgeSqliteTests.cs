using Reactifact.Knowledge;

namespace Reactifact.Tests;

public class KnowledgeSqliteTests
{
    [Fact]
    public async Task SqliteIndex_Uses_Filters_Acl_Keyword_Reconcile_And_Count()
    {
        var directory = Path.Combine(Path.GetTempPath(), "reactifact-knsql-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var index = new SqliteIndex(Path.Combine(directory, "knowledge.db"), dimensions: 2);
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
            await index.UpsertAsync(a, [1f, 0f], "src-a", "ha");
            await index.UpsertBatchAsync([(b, [0f, 1f], "hb")], "src-a");
            Assert.Equal(2, await index.CountAsync());
            Assert.Equal(["a.md", "b.md"], (await index.SearchAsync([1f, 0f], new IndexQuery { TopK = 5 }))
                .Select(hit => hit.SourceUri).ToArray());
            var filtered = await index.SearchAsync([1f, 0f], new IndexQuery
            {
                TopK = 5,
                SourceId = "src-a",
                Filters = new Dictionary<string, string> { ["team"] = "eng" },
            });
            Assert.Equal("a.md", Assert.Single(filtered).SourceUri);
            var hidden = await index.SearchAsync([1f, 0f], new IndexQuery
            {
                TopK = 5,
                Principals = ["sales"],
            });
            Assert.Equal(["b.md"], hidden.Select(hit => hit.SourceUri).ToArray());
            var visible = await index.SearchAsync([1f, 0f], new IndexQuery { TopK = 5, Principals = ["eng"] });
            Assert.Equal(2, visible.Count);
            var keyword = await index.KeywordSearchAsync("beta", new IndexQuery { TopK = 5 });
            Assert.Equal("b.md", Assert.Single(keyword).SourceUri);
            await index.ReconcileAsync("src-a", new Dictionary<string, string> { ["a.md"] = "ha" });
            Assert.Equal(1, await index.CountAsync());
            await Assert.ThrowsAsync<ConfigException>(() => index.SearchAsync([]).AsTask());
            await Assert.ThrowsAsync<ConfigException>(() => index.UpsertAsync(a, [1f, 0f, 0f], "src-a", "x").AsTask());
            var reopened = new SqliteIndex(Path.Combine(directory, "knowledge.db"), dimensions: 2);
            Assert.Equal(1, await reopened.CountAsync());
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task Pipeline_Persists_DocStore_Archive_And_Index_In_Sqlite()
    {
        var directory = Path.Combine(Path.GetTempPath(), "reactifact-knsql2-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var index = new SqliteIndex(Path.Combine(directory, "index.db"), dimensions: 64);
            var store = new SqliteDocStore(Path.Combine(directory, "state.db"));
            var archive = new SqliteDocumentArchive(Path.Combine(directory, "archive.db"));
            var docs = new Dictionary<string, string>
            {
                ["guide.md"] = "# Install\n\nRun the installer.\n\n# Refunds\n\nRefunds within 30 days.",
            };
            var pipeline = new KnowledgePipeline(
                InMemoryConnector.FromText(docs),
                new HashEmbedder(64),
                extractor: new AutoExtractor(),
                chunker: new SectionsChunker(maxTokens: 400, overlap: 40),
                index: index,
                archive: archive);
            var report = await pipeline.RunAsync(incremental: true, docStore: store);
            Assert.Equal(2, report.ChunksIndexed);
            Assert.Equal(2, await index.CountAsync());
            var archived = await archive.GetAsync("guide.md", "memory");
            Assert.NotNull(archived);
            Assert.Equal(2, archived!.Sections.Count);
            var hits = await pipeline.QueryAsync("Refunds", topK: 1, hybrid: true);
            Assert.Equal("guide.md", Assert.Single(hits).SourceUri);
            var second = await pipeline.RunAsync(incremental: true, docStore: store);
            Assert.Equal(1, second.DocumentsSkipped);
            Assert.Equal(0, second.DocumentsChanged);
            Assert.Equal(2, store.Runs("memory").Count);
            Assert.True(store.LastRun("memory")!.Ok);
            Assert.Single(store.Sources());
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
