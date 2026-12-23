using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Reactifact;
using Reactifact.AI;

namespace Reactifact.Tests;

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
