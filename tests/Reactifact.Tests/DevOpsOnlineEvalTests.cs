using System.Net;
using System.Text;
using System.Text.Json;
using Reactifact;
using Reactifact.DevOps;

namespace Reactifact.Tests;

public class DevOpsOnlineEvalTests
{
    [Fact]
    public async Task OnlineEval_Scores_Routed_Runs_And_Tags_Pass_And_Fail()
    {
        var store = new InMemoryTraceStore();
        var resources = DevOpsResources.Build(user: "admin1", memoryBackend: new InMemoryKeyValueStore());
        var app = DevOpsFlow.BuildApplication(resources, store, flow: DevOpsFlow.BuildRouteFlow());
        foreach (var message in new[] { "pods are crashlooping", "gitlab pipeline failed", "run the ansible playbook", "hello there" })
        {
            await app.RunAsync(new UserMsg(message));
        }
        var evaluator = DevOpsOnlineEval.BuildEvaluator(store);
        var report = await evaluator.RunOnceAsync();
        Assert.Equal(4, report.Sampled);
        Assert.Equal(4, report.Evaluated);
        Assert.Equal(0, report.Failed);
        Assert.Equal(4, report.Annotated);
        Assert.Equal(1.0, report.Overall, 3);
        Assert.Equal(1.0, report.Aggregate()["routed"]);
        Assert.Equal(4, store.ListTags().Single(tag => tag.Name == "eval").Count);

        var strict = new OnlineEvaluator(store, DevOpsOnlineEval.Config([DevOpsOnlineEval.RoutedTo("K8sProblem")]));
        var strictReport = await strict.RunOnceAsync();
        Assert.Equal(4, strictReport.Sampled);
        Assert.Equal(3, strictReport.Failed);
        Assert.Equal(3, store.ListTags().Single(tag => tag.Name == "eval:failed").Count);

        using var output = new StringWriter();
        await DevOpsOnlineEval.RunAsync(output);
        var outputText = output.ToString();
        Assert.Contains("runs tagged 'eval': 3", outputText);
        Assert.Contains("runs tagged 'eval:failed': 2", outputText);
    }

    [Fact]
    public async Task DevOps_Web_Hosts_Online_Eval_Endpoints()
    {
        await using var web = DevOpsServer.BuildWebApplication(url: "http://127.0.0.1:0", detectEnvironment: false);
        await web.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(web.Urls.First()) };
        using var chat = new HttpRequestMessage(HttpMethod.Post, "/chat")
        {
            Content = new StringContent(
                "{\"sessionId\":\"eval-1\",\"message\":\"pods are crashlooping in production\"}",
                Encoding.UTF8,
                "application/json"),
        };
        chat.Headers.Add("X-User", "admin1");
        (await client.SendAsync(chat)).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/evals/report")).StatusCode);
        var run = await client.PostAsync("/api/evals/run", null);
        run.EnsureSuccessStatusCode();
        using (var report = JsonDocument.Parse(await run.Content.ReadAsStringAsync()))
        {
            Assert.True(report.RootElement.GetProperty("sampled").GetInt32() >= 1);
            Assert.Equal(0, report.RootElement.GetProperty("failed").GetInt32());
        }
        var summary = await client.GetStringAsync("/api/evals/summary");
        Assert.Contains("\"overall\":1", summary);
        Assert.Contains("evaluated", summary);
        var again = await client.GetStringAsync("/api/evals/report");
        Assert.Contains("\"sampled\"", again);
    }

    [Fact]
    public async Task Branches_Demo_Handles_Reactive_Clean_Merge_And_Conflict()
    {
        var reactiveStore = new InMemoryTraceStore();
        var reactive = await DevOpsBranchesDemo.ReactiveScenarioAsync(reactiveStore);
        var reactiveReply = reactive.Latest<ChatReply>()!;
        Assert.Contains("k8s: worker-2f1", reactiveReply.Data.Text);
        Assert.Contains("gitlab: pipeline #4821", reactiveReply.Data.Text);
        Assert.Contains("ansible: playbook dry-run", reactiveReply.Data.Text);
        var supported = reactive.Relations(sourceId: reactiveReply.Id, relation: Relations.SupportedBy);
        Assert.Equal(3, supported.Count);
        var reactiveTrace = Assert.Single(reactiveStore.List());
        Assert.Equal("reactive", reactiveTrace.Branch);
        Assert.Contains(reactiveTrace.Spans, span => span.Node == "k8s");
        Assert.Contains(reactiveTrace.Spans, span => span.Node == "gitlab");
        Assert.Contains(reactiveTrace.Spans, span => span.Node == "ansible");
        Assert.Contains(reactiveTrace.Spans, span => span.Node == "compose");

        var store = new InMemoryTraceStore();
        var (clean, baseRunId) = await DevOpsBranchesDemo.CleanScenarioAsync(store);
        var reply = clean.Latest<ChatReply>()!.Data;
        Assert.Contains("gitlab: pipeline #4821", reply.Text);
        Assert.Equal(3, clean.ListAll().Count(artifact =>
            artifact.DataType == typeof(K8sReport) || artifact.DataType == typeof(GitlabReport) ||
            artifact.DataType == typeof(AnsibleReport)));
        var traces = store.List();
        Assert.Equal(5, traces.Count);
        var root = traces.Single(trace => trace.Branch == "plan");
        Assert.Equal(root.Id, baseRunId);
        Assert.All(traces.Where(trace => trace.Branch != "plan"),
            trace => Assert.Equal(baseRunId, trace.ParentRunId));
        Assert.Equal(["ansible", "compose", "gitlab", "k8s", "plan"],
            traces.Select(trace => trace.Branch).OrderBy(value => value, StringComparer.Ordinal).ToArray());

        using var output = new StringWriter();
        var conflict = DevOpsBranchesDemo.ConflictScenario(output);
        Assert.Equal("left edit + right edit", conflict.Require<Note>("note:1").Data.Text);
        Assert.Contains("conflict: note:1", output.ToString());

        using var demoOutput = new StringWriter();
        Assert.Equal(0, await DevOpsBranchesDemo.RunAsync(demoOutput));
        var demoText = demoOutput.ToString();
        Assert.Contains("reactive fan-in", demoText);
        Assert.Contains("clean merge", demoText);
        Assert.Contains("conflict", demoText);
        Assert.Contains("resolved note: left edit + right edit", demoText);
    }
}
