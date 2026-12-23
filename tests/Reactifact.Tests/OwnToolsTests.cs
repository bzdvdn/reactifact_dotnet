using System.Text.Json;
using Reactifact;
using Reactifact.AI;

namespace Reactifact.Tests;

public class OwnToolsTests
{
    private sealed record Seed(string Text);
    private sealed record Answer(string Text);

    private sealed class Ops
    {
        [Tool(Name = "kubectl_get", Description = "List pods in a namespace", Group = "k8s", Tags = ["read"])]
        public string GetPods(string namespaceName, int limit = 5, [Injected] string token = "")
        {
            return $"{token}:{namespaceName}:{limit}";
        }

        [Tool(Name = "kubectl_delete", Description = "Delete a pod", Group = "k8s", Destructive = true, RequiresApproval = true)]
        public async Task<string> DeleteAsync(string podName)
        {
            await Task.Yield();
            return "deleted:" + podName;
        }
    }

    private sealed class NeverApprove : IToolApprovalGate
    {
        public int Calls { get; private set; }

        public ValueTask<ToolApprovalOutcome> DecideAsync(LLMTool tool, LLMToolCall call, CancellationToken cancellationToken)
        {
            Calls++;
            return ValueTask.FromResult(ToolApprovalOutcome.Denied);
        }
    }

    private sealed class AllowAll : IToolApprovalGate
    {
        public ValueTask<ToolApprovalOutcome> DecideAsync(LLMTool tool, LLMToolCall call, CancellationToken cancellationToken) =>
            ValueTask.FromResult(ToolApprovalOutcome.Approved);
    }

    [Fact]
    public async Task Own_Tool_Discovery_Builds_Schema_Excludes_Injected_And_Invokes()
    {
        var resources = new RuntimeResources();
        resources.Register("secret-token");
        var tools = LLMTools.FromObject(new Ops(), resources);

        var getPods = Assert.Single(tools, tool => tool.Name == "kubectl_get");
        Assert.Equal("List pods in a namespace", getPods.Description);
        Assert.Equal("k8s", getPods.Group);
        Assert.Equal(["read"], getPods.Tags);
        Assert.False(getPods.Destructive);
        Assert.False(getPods.RequiresApproval);
        using (var schema = JsonDocument.Parse(getPods.ParametersSchema))
        {
            var properties = schema.RootElement.GetProperty("properties");
            Assert.True(properties.TryGetProperty("namespaceName", out _));
            Assert.True(properties.TryGetProperty("limit", out var limit));
            Assert.False(properties.TryGetProperty("token", out _));
            Assert.Equal(5, limit.GetProperty("default").GetInt32());
            Assert.Equal("namespaceName", schema.RootElement.GetProperty("required")[0].GetString());
            Assert.Equal(1, schema.RootElement.GetProperty("required").GetArrayLength());
        }

        var result = await getPods.Handler("{\"namespaceName\":\"prod\"}", new ToolInvocationContext(resources, "c1"), default);

        Assert.Equal("secret-token:prod:5", result);
        var delete = Assert.Single(tools, tool => tool.Name == "kubectl_delete");
        Assert.True(delete.Destructive);
        Assert.True(delete.RequiresApproval);
        var deleted = await delete.Handler("{\"podName\":\"api-1\"}", new ToolInvocationContext(resources, "c2"), default);
        Assert.Equal("deleted:api-1", deleted);
    }

    [Fact]
    public async Task Own_Tool_Function_Wraps_Delegate_With_Required_Parameters()
    {
        var tool = LLMTools.Function(
            (string name, int count) => new string('!', count) + name,
            "shout",
            "Shout a name",
            group: "text");
        using var schema = JsonDocument.Parse(tool.ParametersSchema);
        Assert.Equal(2, schema.RootElement.GetProperty("required").GetArrayLength());
        Assert.Equal("string", schema.RootElement.GetProperty("properties").GetProperty("name").GetProperty("type").GetString());
        Assert.Equal("integer", schema.RootElement.GetProperty("properties").GetProperty("count").GetProperty("type").GetString());

        var result = await tool.Handler("{\"name\":\"hi\",\"count\":2}", new ToolInvocationContext(new RuntimeResources(), "c"), default);

        Assert.Equal("!!hi", result);
    }

    [Fact]
    public async Task Own_Catalog_Searches_And_Enforces_Approval_Gate()
    {
        var deny = new NeverApprove();
        var catalog = LLMToolCatalog.FromObject(new Ops(), approval: deny);

        Assert.Equal(["k8s"], catalog.Groups.ToArray());
        Assert.Equal("kubectl_get", Assert.Single(catalog.Search("pods")).Name);
        Assert.Equal("kubectl_get", Assert.Single(catalog.Search(includeDestructive: false)).Name);
        Assert.Equal(2, catalog.Select().Count);
        Assert.Equal("kubectl_get", catalog.Select(["kubectl_get"]).Single().Name);

        var denied = await Assert.ThrowsAsync<ToolApprovalDeniedException>(() =>
            catalog.InvokeAsync("kubectl_delete", "{\"podName\":\"api-1\"}"));
        Assert.Equal("kubectl_delete", denied.ToolName);
        Assert.Equal(1, deny.Calls);

        var allowCatalog = new LLMToolCatalog(catalog.Tools, new AllowAll());
        var deleted = await allowCatalog.InvokeAsync("kubectl_delete", "{\"podName\":\"api-1\"}");
        Assert.Equal("deleted:api-1", deleted);
        Assert.Contains("not found", (await Assert.ThrowsAsync<KeyNotFoundException>(() =>
            allowCatalog.InvokeAsync("missing"))).Message);
    }

    [Fact]
    public async Task Tracing_LLM_Provider_Records_Spans_Without_Double_Recording_In_ToolLoop()
    {
        var provider = new FakeLLMProvider();
        provider.Enqueue(LLMResponse.Text("direct", "fake-direct", new LLMUsage(2, 1)));
        var flow = new Flow("tracing-own-provider");
        var seed = flow.Input<Seed>();
        var answer = flow.Node<Answer>(
            "ask",
            async ctx =>
            {
                var response = await ((ILLMProvider)ctx.Resources.Require<ILLMProvider>()).CompleteAsync(
                    new LLMRequest { Messages = [LLMMessage.User(ctx.Value<Seed>(seed).Text)], Model = "requested" },
                    ctx.CancellationToken);
                return new Answer(response.Message.Content ?? "");
            },
            Inputs.Of(("seed", seed)));
        flow.Output(answer);
        var resources = new RuntimeResources();
        var traced = provider.WithTracing();
        Assert.Same(traced, traced.WithTracing());
        resources.Register<ILLMProvider>(traced);
        var app = flow.BuildApplication(new RunConfig { Resources = resources, Traces = true });

        var direct = await app.RunAsync(new Seed("hi"));

        Assert.Equal("direct", direct.Require<Answer>().Data.Text);
        var call = Assert.Single(direct.Trace!.LlmCalls);
        Assert.Equal("fake-direct", call.Model);
        Assert.Equal(2, call.PromptTokens);
        Assert.Equal(1, call.CompletionTokens);
        Assert.True(call.Succeeded);

        var loopProvider = new FakeLLMProvider();
        loopProvider.Enqueue(LLMResponse.Text("loop answer", "fake-loop", new LLMUsage(3, 2)));
        var loopFlow = new Flow("tracing-loop-provider");
        var loopSeed = loopFlow.Input<Seed>();
        var loopAnswer = loopFlow.Node<Answer>(
            "agent",
            async ctx =>
            {
                var result = await ToolLoop.RunAsync(
                    loopProvider.WithTracing(),
                    [LLMMessage.User(ctx.Value<Seed>(loopSeed).Text)],
                    [],
                    cancellationToken: ctx.CancellationToken);
                return new Answer(result.FinalText ?? "");
            },
            Inputs.Of(("seed", loopSeed)));
        loopFlow.Output(loopAnswer);

        var loopResult = await loopFlow.BuildApplication(new RunConfig { Traces = true }).RunAsync(new Seed("go"));

        Assert.Equal("loop answer", loopResult.Require<Answer>().Data.Text);
        var loopCall = Assert.Single(loopResult.Trace!.LlmCalls);
        Assert.Equal("fake-loop", loopCall.Model);
        Assert.Equal(3, loopCall.PromptTokens);
        Assert.Equal(2, loopCall.CompletionTokens);
    }

    [Fact]
    public async Task Own_Chat_AskAsync_Returns_Assistant_Text()
    {
        var provider = new FakeLLMProvider();
        provider.Enqueue(LLMResponse.Text("hello back", "fake"));

        var reply = await provider.AskAsync("hello", instructions: "be nice", model: "m1");

        Assert.Equal("hello back", reply);
        var request = Assert.Single(provider.Requests);
        Assert.Equal("be nice", request.SystemPrompt);
        Assert.Equal("m1", request.Model);
        Assert.Equal("hello", Assert.Single(request.Messages).Content);
    }
}
