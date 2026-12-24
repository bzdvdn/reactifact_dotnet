using System.Net;
using System.Text;
using System.Text.Json;
using Reactifact;
using Reactifact.AI;
using Reactifact.FinTechAuditExample;
using Reactifact.RepoAgentExample;
using Reactifact.Sandbox;
using Reactifact.SandboxExample;
using Reactifact.StarterAppExample;
using FinTech = Reactifact.FinTechAuditExample.FinTechAuditExample;
using Repo = Reactifact.RepoAgentExample.RepoAgentExample;
using SandboxDemo = Reactifact.SandboxExample.SandboxExample;
using Starter = Reactifact.StarterAppExample.StarterAppExample;

namespace Reactifact.Tests;

public class V049ExamplesTests
{
    [Fact]
    public async Task FinTechAudit_Computes_Answer_And_Exports_Audit_Receipt()
    {
        var first = await FinTech.RunPipelineAsync();
        var second = await FinTech.RunPipelineAsync();
        Assert.Equal(Audit.ContextHash(first), Audit.ContextHash(second));
        var answer = first.Require<AuditAnswer>("auditanswer:q2").Data;
        Assert.Contains("$45,000", answer.Text);
        Assert.Contains("+12.5%", answer.Text);
        Assert.Equal(45000, answer.Figures["actual"]);
        Assert.Equal(["budget.csv", "policy.md", "transactions.csv"], answer.Citations.ToArray());

        var output = new StringWriter();
        var error = new StringWriter();
        Assert.Equal(0, await FinTech.RunAsync(["--brief"], output, error));
        Assert.Contains("reproducible", output.ToString());
        Assert.Contains("budget.csv, policy.md, transactions.csv", output.ToString());

        output = new StringWriter();
        Assert.Equal(0, await FinTech.RunAsync(["--json"], output, error));
        using var document = JsonDocument.Parse(output.ToString());
        var root = document.RootElement;
        Assert.True(root.GetProperty("reproducible").GetBoolean());
        var audit = root.GetProperty("audit");
        Assert.Equal(64, audit.GetProperty("contextSha256").GetString()!.Length);
        Assert.Equal("AuditAnswer", audit.GetProperty("answer").GetProperty("dataType").GetString());
        Assert.False(string.IsNullOrWhiteSpace(audit.GetProperty("codeVersion").GetString()));
        var sources = audit.GetProperty("sources").EnumerateArray().Select(item => item.GetString()!).ToArray();
        Assert.Contains("transactions.csv", sources);
        Assert.Contains("budget.csv", sources);
        Assert.Contains("policy.md", sources);
        Assert.True(audit.GetProperty("relations").GetArrayLength() >= 4);

        output = new StringWriter();
        Assert.Equal(0, await FinTech.RunAsync(["--help"], output, error));
        Assert.Contains("Usage:", output.ToString());
    }

    [Fact]
    public async Task SandboxExample_Runs_Flow_Parses_Output_And_Fails_Closed()
    {
        var backend = new FakeSandboxBackend(responder: (sandbox, argv) =>
        {
            var script = System.Text.Encoding.UTF8.GetString(sandbox.Files["/workspace/task.py"]);
            Assert.Contains("principal = 1000", script);
            Assert.Equal(["python", "/workspace/task.py"], argv.ToArray());
            return ValueTask.FromResult<object?>(new SandboxResult
            {
                ExitCode = 0,
                Stdout = """{"principal": 1000, "future_value": 1469.33}""",
            });
        });
        var run = await SandboxDemo.RunTaskAsync(null, backend);
        var result = run.Require<CodeResult>().Data;
        Assert.Equal("compound growth", result.Title);
        Assert.Equal(0, result.ExitCode);
        Assert.Equal(1469.33, Assert.IsType<JsonElement>(result.Output!["future_value"]).GetDouble());
        Assert.True(backend.Sessions[0].Closed);
        Assert.Equal(["/workspace/task.py"], backend.Sessions[0].Files.Keys.ToArray());

        var nonJson = new FakeSandboxBackend(responses: [new SandboxResult { ExitCode = 0, Stdout = "not-json" }]);
        var nonJsonResult = (await SandboxDemo.RunTaskAsync(null, nonJson)).Require<CodeResult>().Data;
        Assert.Null(nonJsonResult.Output);
        var failed = new FakeSandboxBackend(responses: [new SandboxResult { ExitCode = 1, Stdout = "partial", Stderr = "err" }]);
        var failedResult = (await SandboxDemo.RunTaskAsync(null, failed)).Require<CodeResult>().Data;
        Assert.Equal(1, failedResult.ExitCode);
        Assert.Null(failedResult.Output);
        Assert.Equal("err", failedResult.Stderr);

        var output = new StringWriter();
        var error = new StringWriter();
        Assert.Equal(0, await SandboxDemo.RunAsync(["--json"], output, error));
        using (var document = JsonDocument.Parse(output.ToString()))
        {
            Assert.Equal(0, document.RootElement.GetProperty("exitCode").GetInt32());
            Assert.Equal("compound growth", document.RootElement.GetProperty("title").GetString());
        }

        output = new StringWriter();
        error = new StringWriter();
        Assert.Equal(2, await SandboxDemo.RunAsync(
            ["--backend", "docker", "--runtime", "reactifact-missing-docker"], output, error));
        Assert.Contains("Sandbox unavailable", error.ToString());

        output = new StringWriter();
        error = new StringWriter();
        Assert.Equal(2, await SandboxDemo.RunAsync(["--backend", "unknown"], output, error));
        Assert.Contains("unknown backend", error.ToString());
    }

    [Fact]
    public async Task StarterApp_Hosts_Offline_Rag_Agent_Tools_Chat_And_Traces()
    {
        await using var web = Starter.BuildWebApplication(
            url: "http://127.0.0.1:0", dataDir: null, provider: null, detectEnvironment: false);
        await web.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(web.Urls.First()) };

        Assert.Contains("reactifact starter app", await client.GetStringAsync("/"));
        using (var provider = JsonDocument.Parse(await client.GetStringAsync("/api/provider")))
        {
            Assert.Equal("offline", provider.RootElement.GetProperty("mode").GetString());
            Assert.Equal(JsonValueKind.Null, provider.RootElement.GetProperty("provider").ValueKind);
        }
        using (var ready = JsonDocument.Parse(await client.GetStringAsync("/api/ready")))
        {
            Assert.True(ready.RootElement.GetProperty("ok").GetBoolean());
            Assert.Equal(0, ready.RootElement.GetProperty("in_flight").GetInt32());
        }

        using var ragResponse = await client.PostAsync("/api/ask", Json("{\"mode\":\"rag\",\"question\":\"how do refunds work?\"}"));
        Assert.Equal(HttpStatusCode.OK, ragResponse.StatusCode);
        using (var rag = JsonDocument.Parse(await ragResponse.Content.ReadAsStringAsync()))
        {
            Assert.Equal("rag", rag.RootElement.GetProperty("mode").GetString());
            Assert.Contains("Refunds are issued within 14 days", rag.RootElement.GetProperty("text").GetString());
            var sources = rag.RootElement.GetProperty("sources").EnumerateArray().Select(item => item.GetString()!).ToArray();
            Assert.Contains("refunds.md", sources);
        }

        using var agentResponse = await client.PostAsync("/api/ask", Json("{\"mode\":\"agent\",\"question\":\"hi\"}"));
        using (var agent = JsonDocument.Parse(await agentResponse.Content.ReadAsStringAsync()))
        {
            Assert.Equal(Starter.OfflineReply, agent.RootElement.GetProperty("text").GetString());
        }
        using var toolsResponse = await client.PostAsync("/api/ask", Json("{\"mode\":\"tools\",\"question\":\"2+2?\"}"));
        using (var tools = JsonDocument.Parse(await toolsResponse.Content.ReadAsStringAsync()))
        {
            Assert.Equal(Starter.OfflineReply, tools.RootElement.GetProperty("text").GetString());
        }
        using var invalid = await client.PostAsync("/api/ask", Json("{\"mode\":\"nope\",\"question\":\"hi\"}"));
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);

        using var chatResponse = await client.PostAsync("/api/chat", Json("{\"session_id\":\"demo\",\"message\":\"hello\"}"));
        Assert.Equal(HttpStatusCode.OK, chatResponse.StatusCode);
        using (var chat = JsonDocument.Parse(await chatResponse.Content.ReadAsStringAsync()))
        {
            Assert.Equal("demo", chat.RootElement.GetProperty("sessionId").GetString());
            Assert.Equal(Starter.OfflineReply, chat.RootElement.GetProperty("reply").GetString());
        }
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/traces")).StatusCode);
        using var traces = JsonDocument.Parse(await client.GetStringAsync("/api/traces"));
        Assert.True(traces.RootElement.GetArrayLength() >= 3);
    }

    [Fact]
    public async Task StarterApp_Uses_Provider_For_Agent_And_Tool_Modes()
    {
        var provider = new FakeLLMProvider();
        provider.Enqueue(LLMResponse.Text("""{"text":"Model answer."}""", "fake"));
        provider.Enqueue(LLMResponse.WithToolCalls(
            [new LLMToolCall("c1", "add", "{\"a\":2,\"b\":3}")], model: "fake"));
        provider.Enqueue(LLMResponse.Text("The sum is 5.", "fake"));
        await using var web = Starter.BuildWebApplication(
            url: "http://127.0.0.1:0", dataDir: null, provider: provider, detectEnvironment: false);
        await web.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(web.Urls.First()) };
        using (var providerInfo = JsonDocument.Parse(await client.GetStringAsync("/api/provider")))
        {
            Assert.Equal("model", providerInfo.RootElement.GetProperty("mode").GetString());
            Assert.Equal("FakeLLMProvider", providerInfo.RootElement.GetProperty("provider").GetString());
        }
        using var agent = await client.PostAsync("/api/ask", Json("{\"mode\":\"agent\",\"question\":\"hi\"}"));
        using (var body = JsonDocument.Parse(await agent.Content.ReadAsStringAsync()))
        {
            Assert.Equal("Model answer.", body.RootElement.GetProperty("text").GetString());
        }
        using var tools = await client.PostAsync("/api/ask", Json("{\"mode\":\"tools\",\"question\":\"add 2 and 3\"}"));
        using (var body = JsonDocument.Parse(await tools.Content.ReadAsStringAsync()))
        {
            Assert.Equal("The sum is 5.", body.RootElement.GetProperty("text").GetString());
        }
    }

    [Fact]
    public async Task RepoAgent_Gates_Destructive_Commit_Behind_Approval()
    {
        var tools = new Repo.RepoTools();
        Assert.Contains("def add", tools.ReadFile("calculator.py"));
        Assert.Contains("outside", tools.ReadFile("../outside"));
        Assert.Contains("not found", tools.ReadFile("missing.py"));
        Assert.Equal("5 passed in 0.02s", tools.RunTests());

        var provider = new FakeLLMProvider();
        provider.Enqueue(LLMResponse.WithToolCalls([new LLMToolCall("c1", "run_tests", "{}")], model: "fake"));
        provider.Enqueue(LLMResponse.Text("Tests pass (5).", "fake"));
        var app = Repo.BuildFlow(provider, tools).BuildApplication();
        var safe = await app.RunAsync(new Ticket("run the tests"));
        Assert.Equal("Tests pass (5).", safe.Require<ChangeReport>().Data.Summary);
        Assert.Empty(safe.Context.PendingQuestions());
        Assert.Empty(tools.Commits);

        var commitProvider = new FakeLLMProvider();
        commitProvider.Enqueue(LLMResponse.WithToolCalls(
            [new LLMToolCall("c2", "git_commit", "{\"message\":\"fix add()\"}")], model: "fake"));
        commitProvider.Enqueue(LLMResponse.Text("Committed the fix.", "fake"));
        var commitTools = new Repo.RepoTools();
        var commitApp = Repo.BuildFlow(commitProvider, commitTools).BuildApplication();
        var first = await commitApp.RunAsync(new Ticket("fix and commit"));
        var pending = Assert.Single(first.Context.PendingQuestions());
        Assert.Equal(QuestionKind.Approval, pending.Data.Kind);
        Assert.Equal("git_commit", pending.Data.Notes!["tool"]);
        Assert.Empty(commitTools.Commits);
        Assert.Null(first.Latest<ChangeReport>());
        first.Context.ResolveQuestion(pending.Id, new ToolApprovalAnswer(true, "go ahead"));
        var second = await commitApp.RunAsync(first.Context);
        Assert.Equal(["fix add()"], commitTools.Commits.ToArray());
        Assert.Equal(["fix add()"], second.Require<ChangeReport>().Data.Commits.ToArray());
        Assert.Equal("Committed the fix.", second.Require<ChangeReport>().Data.Summary);

        var denyProvider = new FakeLLMProvider();
        denyProvider.Enqueue(LLMResponse.WithToolCalls(
            [new LLMToolCall("c3", "git_commit", "{\"message\":\"never\"}")], model: "fake"));
        denyProvider.Enqueue(LLMResponse.Text("Cancelled.", "fake"));
        var denyTools = new Repo.RepoTools();
        var denyApp = Repo.BuildFlow(denyProvider, denyTools).BuildApplication();
        var denied = await denyApp.RunAsync(new Ticket("commit"));
        var deniedPending = Assert.Single(denied.Context.PendingQuestions());
        denied.Context.ResolveQuestion(deniedPending.Id, new ToolApprovalAnswer(false, "no"));
        var afterDeny = await denyApp.RunAsync(denied.Context);
        Assert.Empty(denyTools.Commits);
        Assert.Equal("Cancelled.", afterDeny.Require<ChangeReport>().Data.Summary);

        var output = new StringWriter();
        var error = new StringWriter();
        Assert.Equal(0, await Repo.RunAsync(["--json"], output, error));
        using (var document = JsonDocument.Parse(output.ToString()))
        {
            Assert.False(document.RootElement.GetProperty("denied").GetBoolean());
            Assert.Equal(["fix add()"], document.RootElement.GetProperty("commits_after").EnumerateArray().Select(item => item.GetString()!).ToArray());
        }
    }

    private static StringContent Json(string json) => new(json, Encoding.UTF8, "application/json");
}
