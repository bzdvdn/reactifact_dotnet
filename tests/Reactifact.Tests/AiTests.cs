using System.Diagnostics;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Reactifact;
using Reactifact.AI;

namespace Reactifact.Tests;

[Collection("GlobalState")]
public class AiTests
{
    private sealed record Prompt(string Text);
    private sealed record Draft(string Text);

    [Fact]
    public async Task FakeChatClient_Records_Requests_And_Returns_Scripted_Replies()
    {
        var client = new FakeChatClient("one", "two");

        var first = await client.GetResponseAsync([new ChatMessage(ChatRole.User, "hi")]);
        var second = await client.GetResponseAsync([new ChatMessage(ChatRole.User, "again")]);

        Assert.Equal("one", first.Text);
        Assert.Equal("two", second.Text);
        Assert.Equal(2, client.Requests.Count);
        Assert.Equal("hi", Assert.Single(client.Requests[0].Messages).Text);
        Assert.Equal("again", Assert.Single(client.Requests[1].Messages).Text);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            client.GetResponseAsync([new ChatMessage(ChatRole.User, "third")]));
    }

    [Fact]
    public async Task FakeChatClient_Streams_The_Scripted_Reply()
    {
        var client = new FakeChatClient("streamed");
        var chunks = new List<string>();

        await foreach (var update in client.GetStreamingResponseAsync(
                           [new ChatMessage(ChatRole.User, "hi")]))
        {
            chunks.Add(update.Text);
        }

        Assert.Equal("streamed", string.Concat(chunks));
    }

    [Fact]
    public async Task ReplayChatClient_Records_Then_Replays_And_Rejects_Request_Mismatch()
    {
        var directory = Path.Combine(Path.GetTempPath(), "reactifact-ai-tests", Guid.NewGuid().ToString("N"));
        var path = Path.Combine(directory, "chat.jsonl");
        try
        {
            var recorder = new ReplayChatClient(new FakeChatClient("r1", "r2"), path);
            Assert.False(recorder.IsReplaying);
            var recorded1 = await recorder.GetResponseAsync([new ChatMessage(ChatRole.User, "q1")]);
            var recorded2 = await recorder.GetResponseAsync([new ChatMessage(ChatRole.User, "q2")]);
            Assert.Equal("r1", recorded1.Text);
            Assert.Equal("r2", recorded2.Text);
            Assert.Equal(2, recorder.RecordedTurns);
            Assert.Equal(2, File.ReadAllLines(path).Length);

            var replay = new ReplayChatClient(new FakeChatClient(), path);
            Assert.True(replay.IsReplaying);
            Assert.Equal(2, replay.RecordedTurns);
            Assert.Equal("r1", (await replay.GetResponseAsync([new ChatMessage(ChatRole.User, "q1")])).Text);
            Assert.Equal("r2", (await replay.GetResponseAsync([new ChatMessage(ChatRole.User, "q2")])).Text);

            var mismatch = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                new ReplayChatClient(new FakeChatClient(), path)
                    .GetResponseAsync([new ChatMessage(ChatRole.User, "other")]));
            Assert.Contains("replay mismatch", mismatch.Message);

            Assert.Throws<FileNotFoundException>(() =>
                new ReplayChatClient(new FakeChatClient(), Path.Combine(directory, "missing.jsonl"), recordIfMissing: false));
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    public async Task AgentChat_AskAsync_Passes_Instructions_And_Tools()
    {
        var client = new FakeChatClient("ok");
        AIFunction tool = AgentTools.Function(
            (string name) => "Hello " + name,
            "greet",
            "Greets a person by name");

        var reply = await AgentChat.AskAsync(
            client,
            "hi",
            tools: [tool],
            instructions: "be brief");

        Assert.Equal("ok", reply);
        var request = Assert.Single(client.Requests);
        Assert.Equal("be brief", request.Options!.Instructions);
        Assert.Equal("greet", Assert.Single(request.Options.Tools!).Name);
        Assert.Equal("hi", Assert.Single(request.Messages).Text);
        Assert.IsType<FunctionInvokingChatClient>(client.WithTools());
    }

    private sealed class MathTools
    {
        [Tool(
            Name = "add",
            Description = "Adds two integers.",
            Group = "math",
            Tags = ["pure"])]
        public int Add(
            [System.ComponentModel.Description("First operand.")] int a,
            [System.ComponentModel.Description("Second operand.")] int b) => a + b;
    }

    private sealed class InjectedTools
    {
        [Tool(Name = "describe_counter", Description = "Describes a counter.")]
        public string Describe(
            [System.ComponentModel.Description("Label.")] string label,
            [Injected] Counter counter) => label + ":" + counter.Value;
    }

    private sealed class Counter(int value)
    {
        public int Value { get; } = value;
    }

    [Fact]
    public async Task ToolAttribute_Discovers_Methods_With_Metadata_And_Schema()
    {
        var tools = AgentTools.FromObject(new MathTools());

        var tool = Assert.Single(tools);
        Assert.Equal("add", tool.Name);
        Assert.Equal("Adds two integers.", tool.Description);
        Assert.Equal("math", tool.Group);
        Assert.Equal(["pure"], tool.Tags.ToArray());
        Assert.False(tool.Destructive);
        Assert.False(tool.RequiresApproval);
        Assert.Contains("a", tool.Function.JsonSchema.ToString());
        Assert.Contains("b", tool.Function.JsonSchema.ToString());

        var result = await tool.Function.InvokeAsync(new AIFunctionArguments(
            new Dictionary<string, object?> { ["a"] = 2, ["b"] = 3 }));
        Assert.Equal("5", result?.ToString());
    }

    [Fact]
    public async Task Tool_Injected_Parameter_Is_Resolved_From_RuntimeResources_And_Hidden_From_Schema()
    {
        var resources = new RuntimeResources();
        resources.Register(new Counter(7));
        var tools = AgentTools.FromObject(new InjectedTools(), resources);

        var tool = Assert.Single(tools);
        Assert.DoesNotContain("counter", tool.Function.JsonSchema.ToString());
        Assert.Contains("label", tool.Function.JsonSchema.ToString());

        var result = await tool.Function.InvokeAsync(new AIFunctionArguments(
            new Dictionary<string, object?> { ["label"] = "hits" }));
        Assert.Equal("hits:7", result?.ToString());

        var missing = AgentTools.FromObject(new InjectedTools(), new RuntimeResources());
        await Assert.ThrowsAsync<MissingResourceException>(() =>
            missing.Single().Function.InvokeAsync(new AIFunctionArguments(
                new Dictionary<string, object?> { ["label"] = "hits" })).AsTask());
    }

    private sealed class OpsTools
    {
        public int Restarts { get; private set; }

        [Tool(Name = "kubectl_get", Description = "Get pods in a namespace.", Group = "k8s", Tags = ["read-only"])]
        public string Get([System.ComponentModel.Description("Namespace.")] string namespaceName) =>
            "pods:" + namespaceName;

        [Tool(
            Name = "kubectl_restart",
            Description = "Restart a deployment.",
            Group = "k8s-mutating",
            Tags = ["mutating"],
            Destructive = true,
            RequiresApproval = true)]
        public string Restart([System.ComponentModel.Description("Deployment.")] string deployment)
        {
            Restarts++;
            return "restarted:" + deployment;
        }
    }

    [Fact]
    public async Task ToolCatalog_Searches_Filters_And_Invokes_Tools()
    {
        var catalog = ToolCatalog.FromObject(new OpsTools());

        Assert.Equal(["k8s", "k8s-mutating"], catalog.Groups.ToArray());
        Assert.Equal(2, catalog.Tools.Count);
        Assert.NotNull(catalog.Find("kubectl_get"));
        Assert.Null(catalog.Find("missing"));
        Assert.Equal("kubectl_get", Assert.Single(catalog.Search("pods")).Name);
        Assert.Equal("kubectl_restart", Assert.Single(catalog.Search(tag: "mutating")).Name);
        Assert.Equal("kubectl_restart", Assert.Single(catalog.Search(group: "k8s-mutating")).Name);
        Assert.Equal("kubectl_get", Assert.Single(catalog.Search(query: "get", includeDestructive: false)).Name);
        Assert.DoesNotContain(catalog.Search(includeDestructive: false), tool => tool.Destructive);
        Assert.Equal(["kubectl_get"], catalog.ToAITools(["kubectl_get"]).Select(tool => tool.Name).ToArray());

        var result = await catalog.InvokeAsync(
            "kubectl_get",
            new Dictionary<string, object?> { ["namespaceName"] = "prod" });

        Assert.Equal("pods:prod", result?.ToString());
        await Assert.ThrowsAsync<KeyNotFoundException>(() => catalog.InvokeAsync("missing"));
    }

    [Fact]
    public async Task ToolCatalog_Enforces_Approval_Policy_For_Destructive_Tools()
    {
        var deniedOps = new OpsTools();
        var decisions = new List<string>();
        var deny = new DelegateToolApprovalPolicy((tool, _) =>
        {
            decisions.Add(tool.Name);
            return false;
        });
        var deniedCatalog = new ToolCatalog(AgentTools.FromObject(deniedOps), deny);

        await Assert.ThrowsAsync<ToolApprovalDeniedException>(() =>
            deniedCatalog.InvokeAsync("kubectl_restart", new Dictionary<string, object?> { ["deployment"] = "api" }));
        Assert.Equal(0, deniedOps.Restarts);
        Assert.Equal(["kubectl_restart"], decisions.ToArray());

        // Non-destructive tools are not passed through the policy.
        await deniedCatalog.InvokeAsync("kubectl_get", new Dictionary<string, object?> { ["namespaceName"] = "prod" });
        Assert.Single(decisions);

        var allowedOps = new OpsTools();
        var approvals = 0;
        var approve = new DelegateToolApprovalPolicy((_, _) =>
        {
            approvals++;
            return true;
        });
        var allowedCatalog = new ToolCatalog(AgentTools.FromObject(allowedOps), approve);
        var result = await allowedCatalog.InvokeAsync(
            "kubectl_restart",
            new Dictionary<string, object?> { ["deployment"] = "api" });
        Assert.Equal("restarted:api", result?.ToString());
        Assert.Equal(1, allowedOps.Restarts);
        Assert.Equal(1, approvals);
    }

    [Fact]
    public void WithTools_With_Approval_Installs_Function_Invoker()
    {
        var wrapped = new FakeChatClient().WithTools(
            new DelegateToolApprovalPolicy((_, _) => false),
            AgentTools.FromObject(new OpsTools()));

        var invoking = Assert.IsType<FunctionInvokingChatClient>(wrapped);
        Assert.NotNull(invoking.FunctionInvoker);
    }

    [Fact]
    public async Task Tool_Invocation_Emits_Reactifact_Tool_Activity()
    {
        var activities = new List<Activity>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == ReactifactTelemetry.SourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity =>
            {
                lock (activities)
                {
                    activities.Add(activity);
                }
            },
        };
        ActivitySource.AddActivityListener(listener);
        var catalog = ToolCatalog.FromObject(new OpsTools());

        await catalog.InvokeAsync("kubectl_get", new Dictionary<string, object?> { ["namespaceName"] = "prod" });

        Activity toolActivity;
        lock (activities)
        {
            toolActivity = Assert.Single(activities, activity => activity.OperationName == "reactifact.tool");
        }
        Assert.Equal("kubectl_get", toolActivity.GetTagItem("reactifact.tool.name"));
        Assert.Equal("k8s", toolActivity.GetTagItem("reactifact.tool.group"));
        Assert.Equal(false, toolActivity.GetTagItem("reactifact.tool.destructive"));
        Assert.Equal(false, toolActivity.GetTagItem("reactifact.tool.requires_approval"));
        Assert.Equal(true, toolActivity.GetTagItem("reactifact.tool.succeeded"));
    }

    private sealed class StubHandler(Func<HttpRequestMessage, string, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            return respond(request, body);
        }
    }

    [Fact]
    public async Task OpenAICompatibleChatClient_Sends_Request_And_Parses_Response_And_Usage()
    {
        HttpRequestMessage? seenRequest = null;
        var seenBody = "";
        var handler = new StubHandler((request, body) =>
        {
            seenRequest = request;
            seenBody = body;
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent(
                    "{\"model\":\"server-model\",\"choices\":[{\"message\":{\"role\":\"assistant\",\"content\":\"hello\"}}]," +
                    "\"usage\":{\"prompt_tokens\":3,\"completion_tokens\":2}}",
                    System.Text.Encoding.UTF8,
                    "application/json"),
            };
        });
        using var http = new HttpClient(handler);
        var client = new OpenAICompatibleChatClient(http, "test-model", "https://example.test/v1/", "secret");

        var response = await client.GetResponseAsync(
            [new ChatMessage(ChatRole.User, "hi")],
            new ChatOptions { Temperature = 0.2f, MaxOutputTokens = 32 });

        Assert.Equal("hello", response.Text);
        Assert.Equal("server-model", response.ModelId);
        Assert.Equal(3, response.Usage?.InputTokenCount);
        Assert.Equal(2, response.Usage?.OutputTokenCount);
        Assert.Equal("https://example.test/v1/chat/completions", seenRequest!.RequestUri!.ToString());
        Assert.Equal("Bearer", seenRequest.Headers.Authorization!.Scheme);
        Assert.Equal("secret", seenRequest.Headers.Authorization.Parameter);
        Assert.Contains("\"model\":\"test-model\"", seenBody);
        Assert.Contains("\"role\":\"user\"", seenBody);
        Assert.Contains("\"temperature\":0.2", seenBody);
        Assert.Contains("\"max_tokens\":32", seenBody);
    }

    [Fact]
    public async Task OpenAICompatibleChatClient_Reports_Http_Errors_And_Rejects_Tools()
    {
        var handler = new StubHandler((_, _) => new HttpResponseMessage(System.Net.HttpStatusCode.InternalServerError)
        {
            Content = new StringContent("upstream down"),
        });
        using var http = new HttpClient(handler);
        var client = new OpenAICompatibleChatClient(http, "m", "https://example.test/v1");

        var error = await Assert.ThrowsAsync<HttpRequestException>(() =>
            client.GetResponseAsync([new ChatMessage(ChatRole.User, "hi")]));
        Assert.Contains("500", error.Message);
        Assert.Contains("upstream down", error.Message);
        await Assert.ThrowsAsync<NotSupportedException>(() => client.GetResponseAsync(
            [new ChatMessage(ChatRole.User, "hi")],
            new ChatOptions { Tools = [AgentTools.Function((string s) => s, "echo", "Echo")] }));
    }

    [Fact]
    public async Task ChatClient_Is_Injected_Into_A_Flow_Node_Through_Services()
    {
        var fake = new FakeChatClient("model says hi");
        using var provider = new ServiceCollection()
            .AddSingleton<IChatClient>(fake)
            .BuildServiceProvider();
        var flow = new Flow("ai-flow");
        var prompt = flow.Input<Prompt>();
        var draft = flow.Node<Draft>(
            "draft",
            async ctx =>
            {
                var client = ctx.GetService<IChatClient>();
                var response = await client.GetResponseAsync(
                    [new ChatMessage(ChatRole.User, ctx.Value<Prompt>(prompt).Text)],
                    cancellationToken: ctx.CancellationToken);
                return new Draft(response.Text ?? "");
            },
            Inputs.Of(("prompt", prompt)));
        flow.Output(draft);
        var app = flow.BuildApplication(new RunConfig { Services = provider });

        var result = await app.RunAsync(new Prompt("summarize"));

        Assert.Equal("model says hi", result.Require<Draft>().Data.Text);
        Assert.Equal("summarize", Assert.Single(Assert.Single(fake.Requests).Messages).Text);

        var overridden = app.Override<IChatClient>(new FakeChatClient("overridden"));
        Assert.Equal("overridden", (await overridden.RunAsync(new Prompt("summarize"))).Require<Draft>().Data.Text);
    }
}
