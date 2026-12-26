using System.Net;
using System.Text;
using System.Text.Json;
using Reactifact;
using Reactifact.AI;
using Reactifact.CodeReviewExample;
using Reactifact.ForkLabExample;
using Reactifact.Sqlite;
using Reactifact.WorkspacesExample;
using CodeReview = Reactifact.CodeReviewExample.CodeReviewExample;
using ForkLab = Reactifact.ForkLabExample.ForkLabExample;
using Workspaces = Reactifact.WorkspacesExample.WorkspacesExample;

namespace Reactifact.Tests;

[Collection("GlobalState")]
public class V047ExamplesTests
{
    [Fact]
    public async Task CodeReview_Parses_MultiFile_Diffs_Applies_Rules_And_Merges_LLM_Findings()
    {
        var multi = """
            diff --git a/a.py b/a.py
            --- a/a.py
            +++ b/a.py
            @@ -1,2 +1,4 @@
             value = 1
            +eval(value)
            +password = "hunter2"
            diff --git a/b.py b/b.py
            --- a/b.py
            +++ b/b.py
            @@ -5,2 +5,4 @@
             ok = True
            +except:
            +# TODO: add tests
            """;
        var blocks = CodeReview.SplitDiff(multi);
        Assert.Equal(["a.py", "b.py"], blocks.Select(block => block.Path).ToArray());
        Assert.Single(CodeReview.SplitDiff("just a patch\n+line"));

        var findings = CodeReview.DeterministicFindings("sample.py", """
            @@ -10,2 +10,8 @@
             keep
            +print(secret)
            +eval(user)
            +exec(user)
            +run(shell=True)
            +password = "hunter2"
            +except:
            +# TODO: fix
            """);
        Assert.Contains(findings, item => item is { Line: 11, Rule: "debug-print", Severity: "info" });
        Assert.Contains(findings, item => item is { Line: 12, Rule: "dynamic-code", Severity: "error" });
        Assert.Contains(findings, item => item is { Line: 13, Rule: "dynamic-code", Severity: "error" });
        Assert.Contains(findings, item => item is { Line: 14, Rule: "shell-true", Severity: "error" });
        Assert.Contains(findings, item => item is { Line: 15, Rule: "hardcoded-secret", Severity: "error" });
        Assert.Contains(findings, item => item is { Line: 16, Rule: "bare-except", Severity: "warning" });
        Assert.Contains(findings, item => item is { Line: 17, Rule: "todo", Severity: "info" });

        var offline = await CodeReview.BuildFlow().BuildApplication()
            .RunAsync(new ReviewRequest(multi));
        var offlineReport = offline.Latest<ReviewReport>()!.Data;
        Assert.Equal(2, offlineReport.FileCount);
        Assert.Equal(4, offlineReport.FindingCount);
        Assert.Contains("a.py:2` (dynamic-code)", offlineReport.Text);
        Assert.Contains("a.py:3` (hardcoded-secret)", offlineReport.Text);
        Assert.Contains("b.py:6` (bare-except)", offlineReport.Text);
        Assert.Contains("b.py:7` (todo)", offlineReport.Text);

        var provider = new FakeLLMProvider();
        provider.Enqueue("""
            {"findings":[{"file":"ignored.py","line":2,"severity":"WARNING","rule":"llm-rule","message":"Use subprocess.run instead."}]}
            """);
        var resources = new RuntimeResources();
        resources.Register<ILLMProvider>(provider);
        var reviewed = await CodeReview.BuildFlow()
            .BuildApplication(new RunConfig { Resources = resources })
            .RunAsync(new ReviewRequest("diff --git a/a.py b/a.py\n--- a/a.py\n+++ b/a.py\n@@ -1 +1,2 @@\n x = 1\n+print(x)\n", "Focus on security"));
        var reviewedReport = reviewed.Latest<ReviewReport>()!.Data;
        Assert.Equal(2, reviewedReport.FindingCount);
        Assert.Contains("a.py:2` (llm-rule): Use subprocess.run instead.", reviewedReport.Text);
        Assert.Contains(reviewed.Context.Relations(), relation => relation.RelationName == "reviewed");
        var request = Assert.Single(provider.Requests);
        Assert.Contains("Focus on security", request.Messages[^1].Content ?? "nothing");
    }

    [Fact]
    public async Task CodeReview_CLI_Outputs_Markdown_Json_And_Handles_Errors()
    {
        var output = new StringWriter();
        var error = new StringWriter();
        Assert.Equal(0, await CodeReview.RunAsync(["--demo"], output, error));
        Assert.Contains("# Code review", output.ToString());
        Assert.Contains("**error** `app.py:3` (dynamic-code)", output.ToString());
        Assert.Equal("", error.ToString());

        output = new StringWriter();
        Assert.Equal(0, await CodeReview.RunAsync(["--demo", "--json"], output, error));
        using (var document = JsonDocument.Parse(output.ToString()))
        {
            Assert.Equal(1, document.RootElement.GetProperty("fileCount").GetInt32());
            Assert.Equal(3, document.RootElement.GetProperty("findingCount").GetInt32());
        }

        output = new StringWriter();
        error = new StringWriter();
        Assert.Equal(2, await CodeReview.RunAsync(["--diff", "/no/such/reactifact.diff"], output, error));
        Assert.Contains("diff file not found", error.ToString());

        output = new StringWriter();
        error = new StringWriter();
        Assert.Equal(0, await CodeReview.RunAsync(["--help"], output, error));
        Assert.Contains("Usage:", output.ToString());

        var originalIn = Console.In;
        try
        {
            Console.SetIn(new StringReader("   \n"));
            output = new StringWriter();
            error = new StringWriter();
            Assert.Equal(1, await CodeReview.RunAsync([], output, error));
            Assert.Contains("empty diff", error.ToString());
        }
        finally
        {
            Console.SetIn(originalIn);
        }
    }

    [Fact]
    public async Task ForkLab_Merges_Branches_Resolves_Conflicts_And_Synthesizes_With_LLM()
    {
        var traceStore = new InMemoryTraceStore();
        var merged = await ForkLab.RunAsync(
            "Which design recovers heat?", "HVAC", conflict: false, llm: null, traceStore: traceStore);
        var data = ForkLab.ResultData(merged);
        Assert.Equal(4, data.Evidences);
        Assert.Equal(1, data.Splits["depth"]);
        Assert.Equal(3, data.Splits["breadth"]);
        Assert.Equal(["doc:overview", "doc:design", "doc:field-trial"], data.Sources.ToArray());
        Assert.Equal(4, data.Relations);
        Assert.Contains("[depth]", data.Answer);
        Assert.Contains("Heat recovery is coupled", data.Answer);
        Assert.Contains("Field trials saw", data.Answer);
        Assert.Equal(100, merged.Latest<SharedBudget>()!.Data.Tokens);
        Assert.Equal(3, traceStore.List().Count);
        Assert.All(traceStore.List(), trace => Assert.Equal("forklab", trace.Scope));

        var conflictOutput = new StringWriter();
        var conflict = await ForkLab.RunAsync(
            conflict: true, output: conflictOutput);
        Assert.Equal(120, conflict.Latest<SharedBudget>()!.Data.Tokens);
        Assert.Equal(4, conflict.List<Evidence>().Count);
        Assert.Contains("[conflict] budget:1", conflictOutput.ToString());
        Assert.Contains("[policy] keeping the depth fork's budget", conflictOutput.ToString());

        var provider = new FakeLLMProvider();
        provider.Enqueue("""{"text":"Reworded overview finding."}""");
        provider.Enqueue("""{"text":"Reworded design finding."}""");
        provider.Enqueue("""{"text":"Reworded trial finding."}""");
        provider.Enqueue("""{"text":"Reworded spec finding."}""");
        provider.Enqueue("""{"text":"Synthesized thermal answer."}""");
        var withLlm = await ForkLab.RunAsync(llm: provider, question: "Q", topic: "T");
        var llmData = ForkLab.ResultData(withLlm);
        Assert.Equal("Synthesized thermal answer.", llmData.Answer);
        Assert.Equal(5, provider.Requests.Count);
        Assert.All(withLlm.List<Evidence>(), evidence => Assert.StartsWith("Reworded", evidence.Data.Text));
    }

    [Fact]
    public async Task ForkLab_CLI_Runs_Json_Help_And_Validation()
    {
        var output = new StringWriter();
        var error = new StringWriter();
        Assert.Equal(0, await ForkLab.RunAsync(["--help"], output, error));
        Assert.Contains("Usage:", output.ToString());

        output = new StringWriter();
        error = new StringWriter();
        Assert.Equal(0, await ForkLab.RunAsync(
            ["--question", "Why?", "--topic", "Heat", "--conflict", "--json"], output, error));
        using (var document = JsonDocument.Parse(output.ToString()))
        {
            var root = document.RootElement;
            Assert.Equal(4, root.GetProperty("evidences").GetInt32());
            Assert.Equal(1, root.GetProperty("splits").GetProperty("depth").GetInt32());
            Assert.Equal(3, root.GetProperty("splits").GetProperty("breadth").GetInt32());
            Assert.Contains("[depth]", root.GetProperty("answer").GetString());
            Assert.Equal(3, root.GetProperty("sources").GetArrayLength());
        }

        output = new StringWriter();
        error = new StringWriter();
        Assert.Equal(0, await ForkLab.RunAsync([], output, error));
        Assert.Contains("fork-lab · merge outcome", output.ToString());
        Assert.Contains("branch split: breadth=3, depth=1", output.ToString());
    }

    [Fact]
    public async Task Workspaces_Demo_Research_Flow_And_Scoped_Trace_View()
    {
        var output = new StringWriter();
        var error = new StringWriter();
        Assert.Equal(0, await Workspaces.RunAsync(["--help"], output, error));
        Assert.Contains("Usage:", output.ToString());

        output = new StringWriter();
        Assert.Equal(0, await Workspaces.RunAsync([], output, error));
        Assert.Contains("[research] reply: " + Workspaces.OfflineReply, output.ToString());
        Assert.Contains("scope=research", output.ToString());
        Assert.Contains("scope=ops", output.ToString());
        Assert.Contains("shared trace store: 2 run(s)", output.ToString());
        Assert.Contains("research-only view: 1, ops-only view: 1", output.ToString());

        var provider = new FakeLLMProvider();
        provider.Enqueue(LLMResponse.Text("Thermal energy is recovered by the loop.", "fake"));
        var research = await Workspaces.BuildResearchApplication(provider, new InMemoryTraceStore())
            .RunAsync(new ResearchQuestion("How is energy recovered?"));
        Assert.Equal("Thermal energy is recovered by the loop.", research.Latest<ResearchReply>()!.Data.Text);

        var store = new InMemoryTraceStore();
        var researchStore = new ScopedTraceStore(store, "research");
        var opsStore = new ScopedTraceStore(store, "ops");
        store.Save(new RunTrace { Id = "run:r1", Flow = "research", Scope = "research" });
        store.Save(new RunTrace { Id = "run:o1", Flow = "devops", Scope = "ops" });
        store.Save(new RunTrace { Id = "run:r2", Flow = "research", Scope = "research" });
        Assert.Equal(["run:r1", "run:r2"], researchStore.List().Select(trace => trace.Id).ToArray());
        Assert.Equal(["run:o1"], opsStore.List().Select(trace => trace.Id).ToArray());
        Assert.Equal("run:r2", researchStore.Latest()!.Id);
        Assert.Equal("run:o1", opsStore.Latest()!.Id);
        Assert.Equal("run:o1", opsStore.Get("run:o1")!.Id);
        Assert.Null(opsStore.Get("run:r1"));
        researchStore.Save(new RunTrace { Id = "run:r3", Flow = "research", Scope = "research" });
        Assert.Equal("run:r3", store.Get("run:r3")!.Id);
        researchStore.Clear();
        Assert.Empty(store.List());
        Assert.Throws<ArgumentException>(() => new ScopedTraceStore(store, " "));
    }

    [Fact]
    public async Task Workspaces_Web_Isolates_Dashboards_And_Persists_Shared_Traces()
    {
        var dataDir = Path.Combine(Path.GetTempPath(), "reactifact-workspaces-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dataDir);
        try
        {
            await using var web = Workspaces.BuildWebApplication(
                url: "http://127.0.0.1:0",
                dataDir: dataDir,
                provider: null,
                detectEnvironment: false);
            await web.StartAsync();
            using var client = new HttpClient { BaseAddress = new Uri(web.Urls.First()) };

            Assert.Contains("reactifact workspaces", await client.GetStringAsync("/"));
            Assert.Contains("Research", await client.GetStringAsync("/research/"));
            Assert.Contains("Ops", await client.GetStringAsync("/ops/"));
            Assert.Equal("{\"ok\":true}", await client.GetStringAsync("/health"));

            using var researchRequest = new HttpRequestMessage(HttpMethod.Post, "/research/api/chat")
            {
                Content = new StringContent(
                    "{\"session_id\":\"r-web\",\"message\":\"Explain thermal storage\"}", Encoding.UTF8, "application/json"),
            };
            using var researchResponse = await client.SendAsync(researchRequest);
            Assert.Equal(HttpStatusCode.OK, researchResponse.StatusCode);
            using (var document = JsonDocument.Parse(await researchResponse.Content.ReadAsStringAsync()))
            {
                Assert.Equal(Workspaces.OfflineReply, document.RootElement.GetProperty("reply").GetString());
                Assert.Equal("completed", document.RootElement.GetProperty("outcome").GetString());
            }

            using var opsRequest = new HttpRequestMessage(HttpMethod.Post, "/ops/api/chat")
            {
                Content = new StringContent(
                    "{\"session_id\":\"o-web\",\"message\":\"pods are crashlooping in production\"}", Encoding.UTF8, "application/json"),
            };
            opsRequest.Headers.Add("X-User", "admin1");
            using var opsResponse = await client.SendAsync(opsRequest);
            Assert.Equal(HttpStatusCode.OK, opsResponse.StatusCode);
            using (var document = JsonDocument.Parse(await opsResponse.Content.ReadAsStringAsync()))
            {
                Assert.Equal("completed", document.RootElement.GetProperty("outcome").GetString());
                Assert.Contains("CrashLoopBackOff", document.RootElement.GetProperty("reply").GetString());
            }

            var researchTraces = await client.GetStringAsync("/research/api/ui/traces");
            Assert.Contains("Explain thermal storage", researchTraces);
            Assert.DoesNotContain("crashlooping", researchTraces);
            var opsTraces = await client.GetStringAsync("/ops/api/ui/traces");
            Assert.Contains("crashlooping", opsTraces);
            Assert.DoesNotContain("Explain thermal storage", opsTraces);
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/research/contracts")).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/ops/contracts")).StatusCode);

            await web.StopAsync();
            var database = Path.Combine(dataDir, "traces.db");
            Assert.True(File.Exists(database));
            var persisted = new SqliteTraceStore(database);
            Assert.Equal(2, persisted.List().Count);
            Assert.Single(persisted.List(), trace => trace.Scope == "research");
            Assert.Single(persisted.List(), trace => trace.Scope == "ops");
            Assert.Contains(persisted.List(), trace => trace.SessionId == "r-web");
        }
        finally
        {
            Directory.Delete(dataDir, recursive: true);
        }
    }

    [Fact]
    public void FileKeyValueStore_Returns_Null_For_Missing_Keys_And_Roundtrips()
    {
        var directory = Path.Combine(Path.GetTempPath(), "reactifact-kv-" + Guid.NewGuid().ToString("N"));
        try
        {
            var path = Path.Combine(directory, "nested", "store.json");
            var store = new FileKeyValueStore(path);
            Assert.Null(store.Get("missing"));
            Assert.False(store.Delete("missing"));
            store.Set("b", "two");
            store.Set("a", "one");
            Assert.Equal("one", store.Get("a"));
            Assert.Equal(["a", "b"], store.Keys());
            Assert.True(store.Delete("a"));
            Assert.Null(store.Get("a"));
            var reopened = new FileKeyValueStore(path);
            Assert.Equal("two", reopened.Get("b"));
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }
}
