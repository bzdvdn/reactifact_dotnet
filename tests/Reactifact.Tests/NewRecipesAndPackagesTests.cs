using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Reactifact;
using Reactifact.AI;
using Reactifact.Knowledge;
using Reactifact.Knowledge.AspNetCore;
using MaskingRunner = Reactifact.MaskingExample.MaskingExample;
using OutboxRunner = Reactifact.OutboxExample.OutboxExample;
using Reactifact.Sqlite;

namespace Reactifact.Tests;

public class NewRecipesAndPackagesTests
{
    private sealed record QueryText(string Text);
    private sealed record ResolvedDoc(string Text, string Locator, string Title);
    private sealed record AnswerText(string Text);

    [Fact]
    public void SqliteTraceStore_Persists_Review_Tags_And_Annotations()
    {
        var directory = Path.Combine(Path.GetTempPath(), "reactifact-sqlreview-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, "traces.db");
            var store = new SqliteTraceStore(path);
            store.Save(new RunTrace { Id = "run:1", Flow = "f" });
            store.Save(new RunTrace { Id = "run:2", Flow = "f" });
            Assert.Equal(2, store.TagRuns(["run:1", "run:2", "missing"], "review", note: "look", color: "#ff0000"));
            Assert.Equal(0, store.TagRuns(["missing"], "review"));
            var tag = Assert.Single(store.ListTags());
            Assert.Equal("review", tag.Name);
            Assert.Equal(2, tag.Count);
            Assert.Equal("#ff0000", tag.Color);
            var annotations = store.Annotations("run:1");
            var annotation = Assert.Single(annotations);
            Assert.Equal("look", annotation.Note);
            Assert.Equal("#ff0000", annotation.Color);
            store.SetTagColor("review", "#00ff00");
            Assert.Equal("#00ff00", Assert.Single(store.ListTags()).Color);
            store.RenameTag("review", "checked");
            Assert.Equal("checked", Assert.Single(store.Annotations("run:1")).Tag);
            Assert.Equal("checked", Assert.Single(store.ListTags()).Name);
            Assert.Equal(1, store.UntagRuns(["run:1"], "checked"));
            Assert.Empty(store.Annotations("run:1"));
            Assert.Equal(1, Assert.Single(store.ListTags()).Count);
            store.DeleteTag("checked");
            Assert.Empty(store.ListTags());
            Assert.Empty(store.Annotations("run:2"));

            var reopened = new SqliteTraceStore(path);
            reopened.TagRuns(["run:1"], "eval");
            reopened.Save(new RunTrace { Id = "run:3", Flow = "f" });
            Assert.Equal("eval", Assert.Single(reopened.Annotations("run:1")).Tag);
            reopened.Clear();
            Assert.Empty(reopened.List());
            Assert.Empty(reopened.ListTags());
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task Source_Recipes_Search_FanOut_And_Materialize_Documents()
    {
        var directory = Path.Combine(Path.GetTempPath(), "reactifact-recipes-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            Directory.CreateDirectory(Path.Combine(directory, "docs"));
            await File.WriteAllTextAsync(Path.Combine(directory, "docs", "guide.md"), "# Refunds\n\nRefunds within 30 days.");
            var resources = new RuntimeResources();
            resources.RegisterSource(new FileSystemSource(Path.Combine(directory, "docs"), "docs"));
            var flow = new Flow("sources-recipe");
            var question = flow.Input<QueryText>();
            var refs = flow.AddSearchSources(question, limit: 3);
            var docs = flow.AddMaterializeDoc<ResolvedDoc>(refs);
            var answer = flow.Node<AnswerText>("answer", CreateAnswer, Inputs.Of(("document", docs)));
            flow.Output(answer);
            var app = flow.BuildApplication(new RunConfig { Resources = resources });
            var result = await app.RunAsync(new QueryText("refunds"));
            var sourceRef = Assert.Single(result.Context.List<SourceRef>());
            Assert.Equal("docs", sourceRef.Data.SourceId);
            var document = Assert.Single(result.Context.List<ResolvedDoc>());
            Assert.Contains("Refunds within 30 days", document.Data.Text);
            Assert.Equal("guide.md", document.Data.Locator);
            Assert.Equal("guide.md", document.Data.Title);
            Assert.Contains(result.Context.Relations(sourceId: document.Id),
                relation => relation.RelationName == Relations.MaterializedFrom &&
                            relation.TargetId == sourceRef.Id);
            Assert.Contains("Refunds within 30 days", Assert.Single(result.Context.List<AnswerText>()).Data.Text);
            Assert.StartsWith("ref:", sourceRef.Id, StringComparison.Ordinal);

            var missingErrors = new List<Exception?>();
            var missingFlow = new Flow("missing-source");
            var input = missingFlow.Input<SourceRef>();
            missingFlow.Output(missingFlow.AddMaterializeDoc<ResolvedDoc>(input, onError: (_, error) => missingErrors.Add(error)));
            var missingContext = new Context();
            missingContext.Create(new SourceRef { SourceId = "does-not-exist", Locator = "x" });
            await missingFlow.BuildApplication().RunAsync(missingContext);
            Assert.Single(missingErrors);
            Assert.Null(missingErrors[0]);
            Assert.Empty(missingContext.List<ResolvedDoc>());

            var factoryFlow = new Flow("factory-source");
            var factoryInput = factoryFlow.Input<SourceRef>();
            factoryFlow.Output(factoryFlow.AddMaterializeDoc(factoryInput,
                docFactory: (_, artifact, content) => new ResolvedDoc("custom:" + content, artifact.Data.Locator, "T")));
            var factoryContext = new Context();
            factoryContext.Create(new SourceRef { SourceId = "docs", Locator = "guide.md" });
            await factoryFlow.BuildApplication(new RunConfig { Resources = resources }).RunAsync(factoryContext);
            Assert.StartsWith("custom:# Refunds", Assert.Single(factoryContext.List<ResolvedDoc>()).Data.Text);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static AnswerText CreateAnswer(Artifact<ResolvedDoc> document) => new(document.Data.Text);

    [Fact]
    public void KnowledgeEval_CasesFromDataset_Uses_Defaults_And_Custom_Selectors()
    {
        var binary = new EvalDataset<string, IReadOnlyList<string>>("docs",
        [
            new EvalCase<string, IReadOnlyList<string>>("c1", "refunds", ["guide.md"]),
            new EvalCase<string, IReadOnlyList<string>>("c2", "install", []),
        ]);
        var cases = KnowledgeEval.CasesFromDataset(binary);
        Assert.Equal(2, cases.Count);
        Assert.Equal("c1", cases[0].Name);
        Assert.Equal(["guide.md"], cases[0].Relevant.Keys.ToArray());

        var typed = new EvalDataset<QueryText, ResolvedDoc>("typed",
        [
            new EvalCase<QueryText, ResolvedDoc>("c3", new QueryText("auth"), new ResolvedDoc("x", "auth.md", "Auth")),
        ]);
        var custom = KnowledgeEval.CasesFromDataset(typed,
            input => input.Text,
            expected => [expected.Locator]);
        var one = Assert.Single(custom);
        Assert.Equal("auth", one.Query);
        Assert.Contains("auth.md", one.Relevant.Keys);

        var graded = new EvalDataset<string, IReadOnlyDictionary<string, double>>("graded",
        [
            new EvalCase<string, IReadOnlyDictionary<string, double>>("g1", "pricing", new Dictionary<string, double> { ["p.md"] = 2.0 }),
        ]);
        var gradedCase = Assert.Single(KnowledgeEval.CasesFromDataset(graded));
        Assert.Equal(2.0, gradedCase.Relevant["p.md"]);
        Assert.Empty(KnowledgeEval.CasesFromDataset(new EvalDataset<string, int>("empty",
        [
            new EvalCase<string, int>("skip", "q", 1),
        ])));
        Assert.Empty(KnowledgeEval.CasesFromDataset(new EvalDataset<string, string>("skip-query",
        [
            new EvalCase<string, string>("skip2", " ", "doc"),
        ])));
    }

    [Fact]
    public async Task Knowledge_MapKnowledge_Router_Works_For_Any_Store_And_Ledger()
    {
        var directory = Path.Combine(Path.GetTempPath(), "reactifact-krouter-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var docStore = new JsonDocStore(Path.Combine(directory, "state.json"));
            var index = new MemoryIndex();
            var ledger = new SqliteJobLedger(Path.Combine(directory, "jobs.sqlite3"));
            var job = await ledger.EnqueueAsync(new IngestSpec { SourceId = "kb" });
            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            await using var app = builder.Build();
            app.MapKnowledge(docStore, index, ledger, prefix: "/kb", mapRootApi: true);
            await app.StartAsync();
            try
            {
                using var client = new HttpClient { BaseAddress = new Uri(app.Urls.First()) };
                var page = await client.GetStringAsync("/kb/");
                Assert.Contains("const BASE = '/kb';", page);
                using (var status = JsonDocument.Parse(await client.GetStringAsync("/kb/api/knowledge/status")))
                {
                    Assert.Equal("MemoryIndex", status.RootElement.GetProperty("index").GetProperty("type").GetString());
                    Assert.Equal(0, status.RootElement.GetProperty("index").GetProperty("count").GetInt32());
                    Assert.Equal(0, status.RootElement.GetProperty("sources").GetArrayLength());
                }
                var jobs = await client.GetStringAsync("/kb/api/knowledge/jobs?limit=5");
                Assert.Contains(job!.Id, jobs);
                Assert.Contains(job.Id, await client.GetStringAsync("/api/knowledge/jobs"));
                var cancel = await client.PostAsync($"/kb/api/knowledge/jobs/{job.Id}/cancel", null);
                cancel.EnsureSuccessStatusCode();
                Assert.Contains("\"cancel_requested\":true", await client.GetStringAsync($"/kb/api/knowledge/jobs/{job.Id}"));
                Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/kb/api/knowledge/jobs/missing")).StatusCode);
            }
            finally
            {
                await app.StopAsync();
            }
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task New_Examples_Outbox_And_Masking_Run_Offline()
    {
        using var outboxOutput = new StringWriter();
        using var outboxError = new StringWriter();
        Assert.Equal(0, await OutboxRunner.RunAsync([], outboxOutput, outboxError));
        Assert.Equal("", outboxError.ToString());
        Assert.Contains("7. app-owned retry", outboxOutput.ToString());
        Assert.Contains("[confirmed]", outboxOutput.ToString());

        using var maskingOutput = new StringWriter();
        using var maskingError = new StringWriter();
        Assert.Equal(0, await MaskingRunner.RunAsync([], maskingOutput, maskingError));
        Assert.Equal("", maskingError.ToString());
        Assert.Contains("Ada Lovelace", maskingOutput.ToString());
        Assert.Contains("OK: no identity or contact data crossed the wire.", maskingOutput.ToString());
        Assert.Contains("[[PERSON:", maskingOutput.ToString());

        using var jsonOutput = new StringWriter();
        using var jsonError = new StringWriter();
        Assert.Equal(0, await MaskingRunner.RunAsync(["--json"], jsonOutput, jsonError));
        Assert.Equal("", jsonError.ToString());
        Assert.Contains("TopEmail", jsonOutput.ToString());
        Assert.Contains("Ada Lovelace", jsonOutput.ToString());
        Assert.Contains("OK: no identity", jsonOutput.ToString());
    }
}
