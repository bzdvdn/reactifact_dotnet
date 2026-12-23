using Reactifact;
using Reactifact.Knowledge;
using Reactifact.KnowledgeExample;
using Reactifact.KnowledgeBase;

namespace Reactifact.Tests;

public class KnowledgeBridgeTests
{
    [Fact]
    public async Task Sources_FanOut_And_Collect_Structured_And_Text_Refs()
    {
        var directory = Path.Combine(Path.GetTempPath(), "reactifact-src-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            Directory.CreateDirectory(Path.Combine(directory, "docs"));
            Directory.CreateDirectory(Path.Combine(directory, "costs"));
            await File.WriteAllTextAsync(Path.Combine(directory, "docs", "guide.md"), "# Guide\n\ngpu cost guide");
            await File.WriteAllTextAsync(Path.Combine(directory, "costs", "gpu.csv"), "service,gpu cost usd\na,100\nb,200\n");
            var resources = new RuntimeResources();
            resources.RegisterSource(new FileSystemSource(Path.Combine(directory, "docs"), "docs"));
            resources.RegisterSource(new CsvSource(Path.Combine(directory, "costs"), "costs"));
            var refs = await SourceSearch.SearchAsync(resources, "gpu cost", "owner-1", limit: 5);
            Assert.Equal(2, refs.Count);
            Assert.All(refs, reference => Assert.Equal("owner-1", reference.Metadata["owner_id"]));
            Assert.Contains(refs, reference => reference.SourceId == "docs" && !KnowledgeCommon.IsStructured(reference));
            var table = Assert.Single(refs, reference => reference.SourceId == "costs");
            Assert.True(KnowledgeCommon.IsStructured(table));
            var source = resources.GetSource("costs")!;
            var payload = Assert.IsType<SourceTable>(await source.ResolveAsync(table));
            Assert.Equal(["service", "gpu cost usd"], payload.Columns);
            Assert.Equal(2, payload.Rows.Count);
            Assert.Equal(SourceSearch.SourceRefId(refs[0], "owner-1"), SourceSearch.SourceRefId(refs[0] with { }, "owner-1"));
            Assert.Equal(40, refs[0].StableId().Length);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task IndexSource_Searches_And_Expands_Chunk_Section_And_Document()
    {
        var directory = Path.Combine(Path.GetTempPath(), "reactifact-indexsrc-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var docs = new Dictionary<string, string>
            {
                ["guide.md"] = "# Install\n\nRun the installer carefully.\n\n# Refunds\n\nRefunds within 30 days.",
            };
            var archive = new InMemoryDocumentArchive();
            var pipeline = new KnowledgePipeline(
                InMemoryConnector.FromText(docs),
                new HashEmbedder(64),
                chunker: new SectionsChunker(400, 40),
                index: new MemoryIndex(),
                archive: archive);
            await pipeline.RunAsync();
            var source = new IndexSource(pipeline, archive: archive, sourceId: "kb", expand: "section", hybrid: true);
            Assert.True(source.Preferred);
            var refs = await source.SearchAsync("refunds", limit: 3);
            Assert.All(refs, reference => Assert.Equal("guide.md", reference.Locator));
            Assert.All(refs, reference => Assert.True(reference.Metadata.ContainsKey("retrieval")));
            var hit = Assert.Single(refs, reference =>
                reference.Metadata.TryGetValue("heading", out var heading) && Equals(heading, "Refunds"));
            Assert.NotNull(hit.Score);
            Assert.True(hit.Metadata.ContainsKey("heading"));
            var sectionText = Assert.IsType<string>(await source.ResolveAsync(hit));
            Assert.Contains("Refunds within 30 days", sectionText);
            Assert.StartsWith("# Refunds", sectionText);
            var documentSource = new IndexSource(pipeline, archive: archive, sourceId: "kb", expand: "document");
            var documentText = Assert.IsType<string>(await documentSource.ResolveAsync(hit));
            Assert.Contains("Run the installer carefully", documentText);
            var chunkSource = new IndexSource(pipeline, archive: archive, sourceId: "kb", expand: "chunk");
            var chunkText = Assert.IsType<string>(await chunkSource.ResolveAsync(hit));
            Assert.Contains("Refunds", chunkText);

            var queryOnly = IndexSource.FromIndex(pipeline.Index, pipeline.Embedder, archive, expand: "chunk");
            var queryRefs = await queryOnly.SearchAsync("refunds", limit: 2);
            Assert.NotEmpty(queryRefs);
            Assert.Equal("knowledge:index", queryOnly.SourceId);
            var hitText = Assert.IsType<string>(await queryOnly.ResolveAsync(queryRefs[0]));
            Assert.False(string.IsNullOrWhiteSpace(hitText));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task RetrievalMetrics_And_KnowledgeEval_Work()
    {
        var cases = new List<RetrievalCase>
        {
            new("q1", ["a", "b"]),
            new("q2", new Dictionary<string, double> { ["c"] = 2.0 }),
            new("q3", Array.Empty<string>()),
        };
        var report = await RetrievalEvaluator.EvaluateAsync(cases, (query, limit, _) =>
            ValueTask.FromResult<IReadOnlyList<string>>(query switch
            {
                "q1" => ["a", "x", "b"],
                "q2" => ["x", "c"],
                _ => [],
            }), k: 2);
        Assert.Equal(2, report.Cases.Count(item => !item.Skipped));
        Assert.True(report.Cases[2].Skipped);
        var aggregate = report.Aggregate();
        Assert.Equal(0.75, aggregate["recall"]);
        Assert.Equal(0.75, aggregate["mrr"]);
        Assert.Equal(1.0, aggregate["hit_rate"]);
        report.AssertPassed(new Dictionary<string, double> { ["recall"] = 0.75 });
        Assert.Throws<RetrievalAssertionException>(() =>
            report.AssertPassed(new Dictionary<string, double> { ["recall"] = 0.9 }));
        Assert.Contains("recall", report.Render());

        var pipeline = new KnowledgePipeline(
            InMemoryConnector.FromText(new Dictionary<string, string>
            {
                ["guide.md"] = "# Refunds\n\nRefunds within 30 days.",
            }),
            new HashEmbedder(64),
            index: new MemoryIndex());
        await pipeline.RunAsync();
        var eval = await KnowledgeEval.EvaluatePipelineAsync(
            pipeline,
            [new RetrievalCase("refunds", ["guide.md"])],
            k: 1,
            hybrid: true);
        Assert.Equal(1.0, eval.Aggregate()["recall"]);
    }

    [Fact]
    public async Task SkillLibrary_Loads_And_Matches_Frontmatter()
    {
        var directory = Path.Combine(Path.GetTempPath(), "reactifact-skill-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            await File.WriteAllTextAsync(Path.Combine(directory, "cost-reporting.md"), """
                ---
                name: cost-reporting
                description: How to report a number computed from structured storage table cost data.
                ---
                State the exact computed value explicitly.
                """);
            var library = SkillLibrary.Load(directory);
            var skill = Assert.Single(library.Skills);
            Assert.Equal("cost-reporting", skill.Name);
            Assert.Contains("State the exact", skill.Body);
            Assert.Single(library.Match("reporting an answer backed by a number computed from structured storage table"));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task KnowledgeBase_Cli_Ingests_And_Queries()
    {
        var directory = Path.Combine(Path.GetTempPath(), "reactifact-kbcli-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var docs = Path.Combine(directory, "docs");
            Directory.CreateDirectory(docs);
            await File.WriteAllTextAsync(Path.Combine(docs, "guide.md"), "# Install\n\nRun pip install reactifact.\n\n# Refunds\n\nRefunds within 30 days.");
            var output = new StringWriter();
            var error = new StringWriter();
            var code = await KnowledgeBaseApp.RunAsync(
            [
                "--docs", docs,
                "--db", Path.Combine(directory, "knowledge.db"),
                "--state", Path.Combine(directory, "state.json"),
                "--store", "json",
                "--cache", Path.Combine(directory, "embeddings.json"),
                "--query", "refunds",
                "--top-k", "2",
            ], output, error);
            Assert.Equal(0, code);
            Assert.Equal("", error.ToString());
            var text = output.ToString();
            Assert.Contains("docs: 1 documents", text);
            Assert.Contains("2 chunks indexed", text);
            Assert.Contains("query: refunds", text);
            Assert.Contains("guide.md", text);
            Assert.True(File.Exists(Path.Combine(directory, "knowledge.db")));
            Assert.True(File.Exists(Path.Combine(directory, "state.json")));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
