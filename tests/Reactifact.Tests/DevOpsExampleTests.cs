using System.Net;
using System.Text;
using System.Text.Json;
using Reactifact;
using Reactifact.AI;
using Reactifact.DevOps;

namespace Reactifact.Tests;

public class DevOpsExampleTests
{
    [Fact]
    public async Task Fallback_Flow_Routes_Reports_Renders_And_Indexes_Memory()
    {
        DevOpsCalls.Clear();
        var backend = new InMemoryKeyValueStore();
        var resources = DevOpsResources.Build(memoryBackend: backend);
        var app = DevOpsFlow.BuildApplication(resources);

        var result = await app.RunAsync(new UserMsg("pods are crashlooping in production", "admin1:s1"));

        Assert.Equal(RunOutcome.Completed, result.Outcome);
        var report = Assert.Single(result.Context.List<K8sReport>()).Data;
        Assert.Contains("2 pods: 1 Running, 1 CrashLoopBackOff", report.Text);
        Assert.Contains("production", report.Text);
        var reply = Assert.Single(result.Context.List<ChatReply>()).Data;
        Assert.Equal(report.Text, reply.Text);
        Assert.Equal(1, DevOpsCalls.Count("kubectl_get"));
        var memory = resources.Require<MemoryStore>();
        var hits = await memory.RecallAsync("CrashLoopBackOff", tags: new Dictionary<string, string> { ["kind"] = "report" });
        var hit = Assert.Single(hits);
        Assert.Equal("admin1:s1", hit.Record.SourceSession);
        Assert.Equal("k8s", hit.Record.Tags["system"]);
        Assert.Contains(result.Trace!.Spans, span => span.Node == "route");
        Assert.Contains(result.Trace.Spans, span => span.Node == "k8s:report");
        Assert.Contains(result.Trace.Spans, span => span.Node == "render");
    }

    [Fact]
    public async Task Admin2_Is_Denied_Ansible_Before_The_Agent_Runs()
    {
        DevOpsCalls.Clear();
        var resources = DevOpsResources.Build(user: "admin2", memoryBackend: new InMemoryKeyValueStore());
        var app = DevOpsFlow.BuildApplication(resources);
        var result = await app.RunAsync(new UserMsg("run the ansible playbook"));
        var reply = Assert.Single(result.Context.List<ChatReply>()).Data;
        Assert.Equal("denied", reply.Kind);
        Assert.Contains("Access denied", reply.Text);
        Assert.Empty(result.Context.List<AnsibleReport>());
        Assert.Equal(0, DevOpsCalls.Count("ansible_run"));
    }

    [Fact]
    public async Task Guardrails_Block_Redact_And_Flag()
    {
        var context = new Context();
        var guardrail = new ProductionChangeGuardrail();
        Assert.Equal(GuardrailAction.Violation,
            guardrail.Check(new K8sProblem("delete the prod pods"), context).Action);
        Assert.Equal(GuardrailAction.Allow,
            guardrail.Check(new K8sProblem("delete the prod pods CHG-1042"), context).Action);
        var secret = new SecretRedactionGuardrail().Check(
            new UserMsg("token=abc123 and password: hunter2"), context);
        Assert.Equal(GuardrailAction.Redact, secret.Action);
        var redacted = Assert.IsType<UserMsg>(secret.Data);
        Assert.DoesNotContain("abc123", redacted.Text);
        Assert.DoesNotContain("hunter2", redacted.Text);
        Assert.Contains("[REDACTED]", redacted.Text);
        var screen = DevOpsGuardrails.Screen(DevOpsGuardrails.Policy(), context, "wipe the prod cluster pods");
        Assert.Equal(GuardrailAction.Block, screen.Action);
        Assert.Equal("production_change", screen.Guardrail);

        var blockedResources = DevOpsResources.Build(memoryBackend: new InMemoryKeyValueStore());
        await Assert.ThrowsAsync<GuardrailViolation>(() =>
            DevOpsFlow.BuildApplication(blockedResources).RunAsync(new UserMsg("delete the prod pods")));

        var flaggedResources = DevOpsResources.Build(
            memoryBackend: new InMemoryKeyValueStore(), onViolation: GuardrailAction.Flag);
        var allowed = await DevOpsFlow.BuildApplication(flaggedResources).RunAsync(new UserMsg("delete the prod pods"));
        Assert.NotNull(allowed.Context.Latest<K8sProblem>());
    }

    [Fact]
    public async Task Web_Chat_Routes_Streams_History_And_Shows_Trace_Columns()
    {
        await using var web = DevOpsServer.BuildWebApplication(url: "http://127.0.0.1:0", detectEnvironment: false);
        await web.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(web.Urls.First()) };

        Assert.Contains("DevOps AI", await client.GetStringAsync("/"));
        using var request = new HttpRequestMessage(HttpMethod.Post, "/chat")
        {
            Content = new StringContent(
                "{\"sessionId\":\"ops-1\",\"message\":\"pods are crashlooping in production\"}",
                Encoding.UTF8,
                "application/json"),
        };
        request.Headers.Add("X-User", "admin1");
        var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using (var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync()))
        {
            Assert.False(payload.RootElement.GetProperty("waiting").GetBoolean());
            Assert.Contains("2 pods: 1 Running, 1 CrashLoopBackOff", payload.RootElement.GetProperty("reply").GetString());
            Assert.Equal("k8s", payload.RootElement.GetProperty("data").GetProperty("last").GetProperty("system").GetString());
        }
        using (var history = JsonDocument.Parse(await client.GetStringAsync("/chat/history/ops-1")))
        {
            Assert.Contains(
                history.RootElement.GetProperty("artifacts").EnumerateArray(),
                artifact => artifact.GetProperty("type").GetString()!.EndsWith(".K8sReport", StringComparison.Ordinal));
        }
        using (var state = JsonDocument.Parse(await client.GetStringAsync("/api/runs/ops-1")))
        {
            Assert.Contains(state.RootElement.GetProperty("messages").EnumerateArray(),
                message => message.GetProperty("role").GetString() == "user");
            Assert.Contains(state.RootElement.GetProperty("messages").EnumerateArray(),
                message => message.GetProperty("role").GetString() == "assistant");
        }
        Assert.Contains("/traces/assets/app.css", await client.GetStringAsync("/ui"));
        Assert.Contains("flowchart LR", await client.GetStringAsync("/contracts/mermaid"));
        var tracesPage = await client.GetStringAsync("/traces");
        Assert.Contains("/traces/assets/app.css", tracesPage);
        Assert.Contains("/api/ui/traces", tracesPage);
        using (var columns = JsonDocument.Parse(await client.GetStringAsync("/api/ui/columns")))
        {
            var labels = columns.RootElement.GetProperty("items").EnumerateArray()
                .Select(item => item.GetProperty("label").GetString() ?? "").ToArray();
            Assert.Equal(new[] { "Question", "Pending", "User reply", "Answer" }, labels);
        }
        using (var traces = JsonDocument.Parse(await client.GetStringAsync("/api/ui/traces")))
        {
            var top = traces.RootElement.GetProperty("items")[0];
            Assert.Equal("pods are crashlooping in production",
                top.GetProperty("fields").GetProperty("Question").GetString());
            Assert.Contains("CrashLoopBackOff",
                top.GetProperty("fields").GetProperty("Answer").GetString());
        }

        using var unknown = new HttpRequestMessage(HttpMethod.Post, "/chat")
        {
            Content = new StringContent("{\"sessionId\":\"x\",\"message\":\"hi\"}", Encoding.UTF8, "application/json"),
        };
        unknown.Headers.Add("X-User", "mallory");
        var unauthorized = await client.SendAsync(unknown);
        Assert.Equal(HttpStatusCode.Unauthorized, unauthorized.StatusCode);
        Assert.True(unauthorized.Headers.Contains("X-Allowed-Users"));
    }

    [Fact]
    public async Task Web_Stream_Clarify_Ask_And_Resume()
    {
        var provider = new FakeLLMProvider();
        provider.Enqueue("{\"target\":\"k8s\"}");
        provider.Enqueue("{\"type\":\"ask\",\"text\":\"Which namespace?\"}");
        provider.Enqueue(LLMResponse.WithToolCalls(
            [new LLMToolCall("c1", "kubectl_get", "{\"resource\":\"pods\",\"namespace\":\"production\"}")],
            model: "fake"));
        provider.Enqueue(LLMResponse.Text("Production looks healthy.", "fake"));
        await using var web = DevOpsServer.BuildWebApplication(
            url: "http://127.0.0.1:0", provider: provider, detectEnvironment: false);
        await web.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(web.Urls.First()) };

        var first = await PostStreamAsync(client, "why is the pod down?", "s-hitl", "admin1");
        Assert.Contains("\"waiting\":true", first.Replace(" ", "", StringComparison.Ordinal));
        Assert.Contains("Which namespace?", first);

        var second = await PostStreamAsync(client, "production", "s-hitl", "admin1");
        Assert.Contains("\"waiting\":false", second.Replace(" ", "", StringComparison.Ordinal));
        Assert.Contains("Production looks healthy.", second);
    }

    [Fact]
    public async Task Agent_Flow_Asks_Clarify_Runs_Tool_And_Writes_Memory()
    {
        DevOpsCalls.Clear();
        var provider = new FakeLLMProvider();
        provider.Enqueue("{\"target\":\"k8s\"}");
        provider.Enqueue("{\"type\":\"ask\",\"text\":\"Which namespace?\"}");
        provider.Enqueue(LLMResponse.WithToolCalls(
            [new LLMToolCall("c1", "kubectl_get", "{\"resource\":\"pods\",\"namespace\":\"production\"}")],
            model: "fake"));
        provider.Enqueue(LLMResponse.Text("2 pods in production.", "fake"));
        var resources = DevOpsResources.Build(provider, "admin1", memoryBackend: new InMemoryKeyValueStore());
        var traceStore = new InMemoryTraceStore();
        var app = DevOpsFlow.BuildApplication(resources, traceStore);
        var context = new Context(resources);
        context.Create(new UserMsg("why is the pod down?", "admin1:s1"));

        var first = await app.RunAsync(context);
        var question = Assert.Single(first.Context.PendingQuestions());
        Assert.Equal(QuestionKind.Clarify, question.Data.Kind);
        Assert.Equal("Which namespace?", question.Data.Question);
        Assert.Equal(0, DevOpsCalls.Count("kubectl_get"));

        first.Context.ResolveQuestion(question.Id, new ToolClarifyAnswer("production"));
        var second = await app.RunAsync(first.Context);
        Assert.Null(second.Context.LatestPendingQuestion());
        var report = Assert.Single(second.Context.List<K8sReport>()).Data;
        Assert.Equal("2 pods in production.", report.Text);
        Assert.Equal(1, DevOpsCalls.Count("kubectl_get"));
        var reply = Assert.Single(second.Context.List<ChatReply>()).Data;
        Assert.Equal("2 pods in production.", reply.Text);
        var hits = await resources.Require<MemoryStore>().RecallAsync("production",
            tags: new Dictionary<string, string> { ["kind"] = "report" });
        Assert.Equal("admin1:s1", Assert.Single(hits).Record.SourceSession);
        Assert.True(traceStore.List().Count >= 2);
    }

    [Fact]
    public async Task Agent_Flow_Pauses_For_Restart_Approval_Then_Runs()
    {
        DevOpsCalls.Clear();
        var provider = new FakeLLMProvider();
        provider.Enqueue("{\"target\":\"k8s\"}");
        provider.Enqueue(LLMResponse.WithToolCalls(
            [new LLMToolCall("c1", "kubectl_restart", "{\"deployment\":\"api\",\"namespace\":\"production\"}")],
            model: "fake"));
        provider.Enqueue(LLMResponse.Text("Restart requested.", "fake"));
        var resources = DevOpsResources.Build(provider, memoryBackend: new InMemoryKeyValueStore());
        var app = DevOpsFlow.BuildApplication(resources);
        var context = new Context(resources);
        context.Create(new UserMsg("restart api in production"));

        var first = await app.RunAsync(context);
        var pending = Assert.Single(first.Context.PendingQuestions());
        Assert.Equal(QuestionKind.Approval, pending.Data.Kind);
        Assert.Contains("kubectl_restart", pending.Data.Question);
        Assert.Equal(0, DevOpsCalls.Count("kubectl_restart"));

        first.Context.ResolveQuestion(pending.Id, new ToolApprovalAnswer(true, "approved"));
        var second = await app.RunAsync(first.Context);
        Assert.Equal("Restart requested.", Assert.Single(second.Context.List<ChatReply>()).Data.Text);
        Assert.Equal(1, DevOpsCalls.Count("kubectl_restart"));
    }

    [Fact]
    public void Agent_Tools_Expose_Metadata_And_Exclude_CancellationToken()
    {
        var tools = LLMTools.FromObject(new DevOpsK8sTools(new FakeK8sClient()));
        var get = Assert.Single(tools, tool => tool.Name == "kubectl_get");
        using var schema = JsonDocument.Parse(get.ParametersSchema);
        Assert.False(schema.RootElement.GetProperty("properties").TryGetProperty("cancellationToken", out _));
        Assert.True(schema.RootElement.GetProperty("properties").TryGetProperty("resource", out _));
        Assert.True(schema.RootElement.GetProperty("properties").TryGetProperty("namespace", out _));
        Assert.Equal("Get Kubernetes resource", get.Title);
        Assert.Contains("pods", get.Keywords);
        var restart = Assert.Single(tools, tool => tool.Name == "kubectl_restart");
        Assert.True(restart.RequiresApproval);
        Assert.True(restart.Destructive);
        Assert.True(restart.Mutating);
        Assert.Contains("restart", restart.Keywords);
        var gitlab = LLMTools.FromObject(new DevOpsGitLabTools(new FakeGitLabClient()));
        Assert.Contains(gitlab, tool => tool.Name == "gitlab_search");
        Assert.Contains(gitlab, tool => tool.Name == "gitlab_pipeline");
        var ansible = LLMTools.FromObject(new DevOpsAnsibleTools(new FakeAnsibleClient()));
        Assert.Contains(ansible, tool => tool.Name == "ansible_run");
    }

    [Fact]
    public async Task Memory_Is_Namespaced_Per_User_And_Forgettable_By_Source()
    {
        var backend = new InMemoryKeyValueStore();
        var admin1 = DevOpsResources.Build(user: "admin1", memoryBackend: backend);
        var admin2 = DevOpsResources.Build(user: "admin2", memoryBackend: backend);
        await DevOpsFlow.BuildApplication(admin1).RunAsync(
            new UserMsg("pods are crashlooping in production", "admin1:s1"));
        Assert.Single(await admin1.Require<MemoryStore>().RecallAsync("CrashLoopBackOff"));
        Assert.Empty(await admin2.Require<MemoryStore>().RecallAsync("CrashLoopBackOff"));
        Assert.Equal(1, await admin1.Require<MemoryStore>().ForgetSourceAsync("admin1:s1"));
        Assert.Empty(await admin1.Require<MemoryStore>().RecallAsync("CrashLoopBackOff"));
    }

    [Fact]
    public void Policy_Distinguishes_Admin_And_Analyst()
    {
        Assert.True(DevOpsPolicy.Policy.Authorize(DevOpsPolicy.PrincipalFor("admin1"), "run", "ansible"));
        Assert.False(DevOpsPolicy.Policy.Authorize(DevOpsPolicy.PrincipalFor("admin2"), "run", "ansible"));
        Assert.True(DevOpsPolicy.Policy.Authorize(DevOpsPolicy.PrincipalFor("admin2"), "run", "k8s"));
        Assert.True(DevOpsPolicy.Policy.Authorize(DevOpsPolicy.PrincipalFor("admin2"), "execute", "kubectl_get"));
        Assert.False(DevOpsPolicy.Policy.Authorize(DevOpsPolicy.PrincipalFor("admin2"), "execute", "ansible_run"));
    }

    private static async Task<string> PostStreamAsync(
        HttpClient client,
        string message,
        string sessionId,
        string user)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/chat/stream")
        {
            Content = new StringContent(
                JsonSerializer.Serialize(new { message, session_id = sessionId }),
                Encoding.UTF8,
                "application/json"),
        };
        request.Headers.Add("X-User", user);
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadAsStringAsync();
    }
}
