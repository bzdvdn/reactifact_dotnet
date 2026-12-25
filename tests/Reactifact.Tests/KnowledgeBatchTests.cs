using Reactifact.Knowledge;

namespace Reactifact.Tests;

public class KnowledgeBatchTests
{
    private static Dictionary<string, string> FiveDocs() => new()
    {
        ["a.md"] = "# A\n\nalpha",
        ["b.md"] = "# B\n\nbeta",
        ["c.md"] = "# C\n\ngamma",
        ["d.md"] = "# D\n\ndelta",
        ["e.md"] = "# E\n\nepsilon",
    };

    [Fact]
    public async Task Pipeline_NonIncremental_Batches_Process_All_Documents()
    {
        var index = new MemoryIndex();
        var pipeline = new KnowledgePipeline(
            InMemoryConnector.FromText(FiveDocs()), new HashEmbedder(32), index: index);
        var report = await pipeline.RunAsync(batchSize: 2);

        Assert.Equal(IngestStatus.Ok, report.Status);
        Assert.Equal(5, report.DocumentsIngested);
        Assert.Equal(5, await index.CountAsync());
    }

    [Fact]
    public async Task Pipeline_Incremental_Listing_Batches_Process_And_Skip_All_Documents()
    {
        var directory = Path.Combine(Path.GetTempPath(), "reactifact-batch-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var statePath = Path.Combine(directory, "state.json");
            var index = new MemoryIndex();
            var first = new KnowledgePipeline(
                InMemoryConnector.FromText(FiveDocs()), new HashEmbedder(32), index: index);
            var report = await first.RunAsync(incremental: true, statePath: statePath, batchSize: 2);
            Assert.Equal(5, report.DocumentsIngested);
            Assert.Equal(5, await index.CountAsync());

            var second = new KnowledgePipeline(
                InMemoryConnector.FromText(FiveDocs()), new HashEmbedder(32), index: index);
            var skipped = await second.RunAsync(incremental: true, statePath: statePath, batchSize: 2);
            Assert.Equal(5, skipped.DocumentsSkipped);
            Assert.Equal(0, skipped.DocumentsChanged);
            Assert.Equal(0, skipped.ChunksIndexed);
            Assert.Equal(5, await index.CountAsync());
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
