using Reactifact.Knowledge;

namespace Reactifact.Tests;

/// <summary>Opt-in live contract checks; run when REACTIFACT_TEST_QDRANT/CHROMA are set.</summary>
public class KnowledgeLiveIndexTests
{
    private static Chunk Chunk(string text) => new()
    {
        Text = text,
        SourceUri = "live/doc.md",
        Metadata = new Dictionary<string, object?>
        {
            ["acl"] = new[] { "team" },
            ["chunk_index"] = 0,
        },
    };

    [Fact]
    public async Task Qdrant_Index_Live_Roundtrip_When_Configured()
    {
        var url = Environment.GetEnvironmentVariable("REACTIFACT_TEST_QDRANT");
        if (string.IsNullOrWhiteSpace(url))
        {
            return;
        }
        var collection = "reactifact_live_" + Guid.NewGuid().ToString("N")[..12];
        await using var index = new QdrantIndex(
            url, collection, dimensions: 4, httpPolicy: OutboundHttpPolicy.AllowLocal);
        var item = Chunk("live qdrant refund policy");
        await index.UpsertAsync(item, [1f, 0f, 0f, 0f], "docs", "hash-1");
        Assert.Equal(1, await index.CountAsync());
        var hits = await index.SearchAsync([1f, 0f, 0f, 0f], new IndexQuery
        {
            TopK = 5,
            Principals = ["team"],
        });
        Assert.Contains(hits, hit => hit.SourceUri == "live/doc.md");
        var keyword = await index.KeywordSearchAsync("refund", new IndexQuery { TopK = 5 });
        Assert.Contains(keyword, hit => hit.Text.Contains("refund", StringComparison.Ordinal));
        await index.ReconcileAsync("docs", new Dictionary<string, string> { ["live/doc.md"] = "hash-1" });
        Assert.Equal(1, await index.CountAsync());
    }

    [Fact]
    public async Task Chroma_Index_Live_Roundtrip_When_Configured()
    {
        var url = Environment.GetEnvironmentVariable("REACTIFACT_TEST_CHROMA");
        if (string.IsNullOrWhiteSpace(url))
        {
            return;
        }
        var collection = "reactifact_live_" + Guid.NewGuid().ToString("N")[..12];
        await using var index = new ChromaIndex(
            url, collection, dimensions: 4, httpPolicy: OutboundHttpPolicy.AllowLocal);
        var item = Chunk("live chroma refund policy");
        await index.UpsertAsync(item, [1f, 0f, 0f, 0f], "docs", "hash-1");
        Assert.Equal(1, await index.CountAsync());
        var hits = await index.SearchAsync([1f, 0f, 0f, 0f], new IndexQuery
        {
            TopK = 5,
            Principals = ["team"],
        });
        Assert.Contains(hits, hit => hit.SourceUri == "live/doc.md");
        await index.ReconcileAsync("docs", new Dictionary<string, string> { ["live/doc.md"] = "hash-1" });
        Assert.Equal(1, await index.CountAsync());
    }
}
