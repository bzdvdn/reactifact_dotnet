using System.Net;
using System.Text;
using System.Text.Json;
using Reactifact;
using Reactifact.AI;
using Reactifact.DevOps;

namespace Reactifact.Tests;

public class DevOpsExampleTests
{
    [Theory]
    [InlineData("pods are crashlooping in production", "k8s", "3 pods CrashLoopBackOff in production")]
    [InlineData("gitlab pipeline failed in project-42", "gitlab", "pipeline #128 failed on main in project-42")]
    [InlineData("ansible playbook failed in inventory-prod", "ansible", "deploy.yml failed at task restart-api in inventory-prod")]
    public async Task Domain_Request_Routes_To_Specialist_And_Builds_Reply(
        string text,
        string domain,
        string summary)
    {
        using var services = DevOpsFlow.BuildServices();
        var app = DevOpsFlow.BuildApplication(services);

        var result = await app.RunAsync(new UserRequest(text));

        Assert.Equal(RunOutcome.Completed, result.Outcome);
        var report = result.Require<InvestigationReport>();
        Assert.Equal(domain, report.Data.Domain);
        Assert.Equal(summary, report.Data.Summary);
        Assert.Single(result.Context.List<InvestigationReport>());
        var reply = result.Require<FinalReply>();
        Assert.Contains($"[{domain}] {summary}", reply.Data.Text);
        Assert.Equal(3, result.Runs);
        Assert.Equal(
            ["route", "investigate_" + domain, "reply"],
            result.Trace!.Spans.Select(span => span.Node).ToArray());
        Assert.Contains(result.Context.Relations(sourceId: reply.Id),
            relation => relation.RelationName == Relations.DerivedFrom &&
                        result.Context.Get(relation.TargetId) is Artifact<InvestigationReport>);
    }

    [Fact]
    public async Task DevOps_Web_Chat_Routes_Request_And_Shows_History_And_UI()
    {
        await using var web = DevOpsServer.BuildWebApplication(url: "http://127.0.0.1:0", detectEnvironment: false);
        await web.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(web.Urls.First()) };

        Assert.Contains("DevOps Assistant", await client.GetStringAsync("/"));
        var response = await client.PostAsync(
            "/chat",
            new StringContent(
                "{\"sessionId\":\"ops-1\",\"message\":\"pods are crashlooping in production\"}",
                Encoding.UTF8,
                "application/json"));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using (var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync()))
        {
            Assert.False(payload.RootElement.GetProperty("waiting").GetBoolean());
            Assert.Contains("3 pods CrashLoopBackOff in production", payload.RootElement.GetProperty("reply").GetString());
            Assert.Equal("k8s", payload.RootElement.GetProperty("data").GetProperty("last").GetProperty("domain").GetString());
        }
        using (var history = JsonDocument.Parse(await client.GetStringAsync("/chat/history/ops-1")))
        {
            Assert.Contains(
                history.RootElement.GetProperty("artifacts").EnumerateArray(),
                artifact => artifact.GetProperty("type").GetString()!.EndsWith(".InvestigationReport", StringComparison.Ordinal));
        }
        Assert.Contains("/traces/assets/app.css", await client.GetStringAsync("/ui"));
        Assert.Contains("flowchart LR", await client.GetStringAsync("/contracts/mermaid"));
        var tracesPage = await client.GetStringAsync("/traces");
        Assert.Contains("/traces/assets/app.css", tracesPage);
        Assert.Contains("/api/ui/traces", tracesPage);
        using (var columns = JsonDocument.Parse(await client.GetStringAsync("/api/ui/columns")))
        {
            Assert.Equal(2, columns.RootElement.GetProperty("total").GetInt32());
            Assert.Equal("Domain", columns.RootElement.GetProperty("items")[0].GetProperty("label").GetString());
        }
        using (var traces = JsonDocument.Parse(await client.GetStringAsync("/api/ui/traces")))
        {
            Assert.Equal(1, traces.RootElement.GetProperty("total").GetInt32());
            var fields = traces.RootElement.GetProperty("items")[0].GetProperty("fields");
            Assert.Equal("k8s", fields.GetProperty("Domain").GetString());
            Assert.Contains("CrashLoopBackOff", fields.GetProperty("Summary").GetString());
        }
    }

    [Fact]
    public async Task DevOps_Agent_Flow_Uses_Tools_And_Pauses_For_Restart_Approval()
    {
        using var services = DevOpsFlow.BuildServices();
        var provider = new FakeLLMProvider();
        provider.Enqueue(LLMResponse.WithToolCalls(
            [new LLMToolCall("c1", "kubectl_get", "{\"resource\":\"pods\",\"namespaceName\":\"production\"}")],
            model: "fake"));
        provider.Enqueue(LLMResponse.WithToolCalls(
            [new LLMToolCall("c2", "kubectl_restart", "{\"deployment\":\"api\",\"namespaceName\":\"production\"}")],
            model: "fake"));
        provider.Enqueue(LLMResponse.Text("Cluster is healthy in production.", "fake", new LLMUsage(20, 5)));
        var app = DevOpsFlow.BuildAgentApplication(services, provider);

        var first = await app.RunAsync(new UserRequest("restart api in production if pods are failing"));

        Assert.Null(first.Latest<FinalReply>());
        var pending = Assert.Single(first.Context.PendingQuestions());
        Assert.Equal(QuestionKind.Approval, pending.Data.Kind);
        Assert.Contains("kubectl_restart", pending.Data.Question);
        Assert.Equal("kubectl_restart", pending.Data.Notes!["tool"]);
        var firstTool = Assert.Single(first.Trace!.ToolCalls);
        Assert.Equal("kubectl_get", firstTool.Name);
        Assert.True(firstTool.Succeeded);
        Assert.Equal(2, first.Trace.LlmCalls.Count);
        Assert.Equal(2, provider.Requests.Count);

        first.Context.ResolveQuestion(pending.Id, new ToolApprovalAnswer(true, "approved"));
        var second = await app.RunAsync(first.Context);

        Assert.Equal("Cluster is healthy in production.", second.Require<FinalReply>().Data.Text);
        var restart = Assert.Single(second.Trace!.ToolCalls);
        Assert.Equal("kubectl_restart", restart.Name);
        Assert.True(restart.Succeeded);
        Assert.True(restart.RequiresApproval);
        Assert.Equal(3, provider.Requests.Count);
        Assert.Equal(20, Assert.Single(second.Trace.LlmCalls).PromptTokens);
        Assert.Equal("restart api in production", second.Context.Latest<ToolAgentReply>()!.Data.Messages
            .Last(message => message.Role == LLMRole.Tool).Content);
    }

    [Fact]
    public void DevOps_Agent_Tools_Exclude_CancellationToken_From_Schema()
    {
        var tools = LLMTools.FromObject(new K8sTools(new FakeK8sClient()));

        var get = Assert.Single(tools, tool => tool.Name == "kubectl_get");
        using var schema = JsonDocument.Parse(get.ParametersSchema);
        Assert.False(schema.RootElement.GetProperty("properties").TryGetProperty("cancellationToken", out _));
        Assert.True(schema.RootElement.GetProperty("properties").TryGetProperty("resource", out _));
        Assert.True(schema.RootElement.GetProperty("properties").TryGetProperty("namespaceName", out _));
        var restart = Assert.Single(tools, tool => tool.Name == "kubectl_restart");
        using var restartSchema = JsonDocument.Parse(restart.ParametersSchema);
        Assert.False(restartSchema.RootElement.GetProperty("properties").TryGetProperty("cancellationToken", out _));
        Assert.False(restartSchema.RootElement.GetProperty("properties").TryGetProperty("client", out _));
    }

    private sealed class ListProgress<T> : IProgress<T>
    {
        public List<T> Items { get; } = [];

        public void Report(T value) => Items.Add(value);
    }

    [Fact]
    public async Task Domain_Functions_Can_Report_Multiple_Progress_Steps_Directly()
    {
        var routed = DevOpsDomain.Route(new UserRequest("pods are crashlooping in production"));
        var progress = new ListProgress<string>();

        var report = await DevOpsDomain.InvestigateK8sAsync(
            routed, new FakeK8sClient(), CancellationToken.None, progress);

        Assert.Contains("3 pods CrashLoopBackOff in production", report.Summary);
        Assert.Equal(3, progress.Items.Count);
        Assert.Contains("Connecting to Kubernetes cluster (production)…", progress.Items);
        Assert.Contains("Listing pods and reading their statuses…", progress.Items);
        Assert.Contains("Analyzing pods in production…", progress.Items);
    }

    [Fact]
    public async Task DevOps_Flow_Forwards_Domain_Progress_Through_NodeContext()
    {
        using var services = DevOpsFlow.BuildServices();
        var app = DevOpsFlow.BuildApplication(services);
        var progress = new ListProgress<ProgressEvent>();

        var result = await app.RunAsync(
            new UserRequest("gitlab pipeline failed in project-42"),
            budget: null,
            progress: progress);

        Assert.Equal(RunOutcome.Completed, result.Outcome);
        var messages = progress.Items.Where(item => item.Kind == ProgressKind.Agent)
            .Select(item => item.Message ?? "").ToArray();
        Assert.Contains("Connecting to GitLab project project-42…", messages);
        Assert.Contains("Reading the latest pipeline…", messages);
        Assert.Contains("Summarizing failed jobs in project-42…", messages);
        var forwarded = Assert.Single(progress.Items, item => item.Message == "Reading the latest pipeline…");
        Assert.Equal("investigate_gitlab", forwarded.Node);
        Assert.Equal(ProgressKind.Agent, forwarded.Kind);
    }

    [Fact]
    public async Task Domain_Functions_Work_Without_Flow_Or_Runtime()
    {
        var routed = DevOpsDomain.Route(new UserRequest("pods are crashlooping in production"));
        Assert.Equal("k8s", routed.Domain);
        Assert.Equal("production", routed.Target);
        Assert.Equal("gitlab", DevOpsDomain.Route(new UserRequest("gitlab pipeline failed")).Domain);
        Assert.Equal("ansible", DevOpsDomain.Route(new UserRequest("playbook failed")).Domain);

        var report = await DevOpsDomain.InvestigateK8sAsync(routed, new FakeK8sClient(), CancellationToken.None);
        var reply = DevOpsDomain.FormatReply(report);
        Assert.Contains("3 pods CrashLoopBackOff in production", reply.Text);
    }

    [Fact]
    public void Wiring_Shows_Specialist_FanIn_Edges_For_AnyOf()
    {
        var flow = DevOpsFlow.BuildFlow();

        Assert.Empty(flow.Validate());
        var wiring = flow.Wiring();
        Assert.Equal("devops-assistant", wiring.Flow);
        var reply = wiring.Nodes.Single(node => node.Name == "reply");
        var binding = Assert.Single(reply.Inputs);
        Assert.Contains(ArtifactTypes.IdOf(typeof(InvestigationReport)), binding.AnyOfTypes);
        var fanIn = wiring.Edges.Where(edge => edge.ToNode == "reply").ToArray();
        Assert.Equal(3, fanIn.Length);
        Assert.Equal(
            ["investigate_ansible", "investigate_gitlab", "investigate_k8s"],
            fanIn.Select(edge => edge.FromNode ?? "").OrderBy(name => name, StringComparer.Ordinal).ToArray());
        Assert.All(fanIn, edge => Assert.Equal(ArtifactTypes.IdOf(typeof(InvestigationReport)), edge.Type));
        Assert.Equal(3, wiring.Edges.Count(edge => edge.FromNode == "route"));
        var mermaid = flow.Mermaid();
        Assert.Contains("node_investigate_k8s --> node_reply", mermaid);
        Assert.Contains("node_route --> node_investigate_gitlab", mermaid);
    }
}
