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
