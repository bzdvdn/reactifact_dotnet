using System.Collections.Concurrent;
using Reactifact;

namespace Reactifact.Tests;

public class ChatEngineTests
{
    private sealed record Prompt(string Text);
    private sealed record Answer(string Text);

    private static Chat BuildChat(Application app, ISessionStore? store = null) => new(app, new ChatConfig
    {
        Store = store ?? new InMemorySessionStore(),
        SeedFactory = (message, _) => new Prompt(message),
        ReplyFactory = result => result.Latest<Answer>()?.Data.Text ?? "",
    });

    [Fact]
    public async Task Chat_Stream_Emits_Session_Status_And_Terminal_And_Invoke_Returns_Result()
    {
        var flow = new Flow("chat-core");
        var prompt = flow.Input<Prompt>();
        var answer = flow.Node<Answer>(
            "answer",
            ctx =>
            {
                ctx.Progress("Thinking…", ProgressKind.Agent);
                ctx.Progress("Calling tool…", ProgressKind.Tool,
                    new Dictionary<string, object?> { ["tool"] = "echo" });
                return new Answer(ctx.Value<Prompt>(prompt).Text.ToUpperInvariant());
            },
            Inputs.Of(("prompt", prompt)));
        flow.Output(answer);
        var chat = BuildChat(flow.BuildApplication());
        var events = new List<ChatEvent>();
        const string sid = "chat-core-1";

        await foreach (var item in chat.StreamAsync("hello", sid))
        {
            events.Add(item);
        }

        Assert.Equal(ChatEventKind.Session, events[0].Kind);
        Assert.Equal(sid, events[0].SessionId);
        Assert.Contains(events, item => item.Kind == ChatEventKind.Status && item.Message == "Thinking…" &&
                                         item.SourceKind == "agent");
        var tool = Assert.Single(events, item => item.Kind == ChatEventKind.Tool);
        Assert.Equal("Calling tool…", tool.Message);
        Assert.Equal("echo", tool.Data["tool"]);
        var message = Assert.Single(events, item => item.Kind == ChatEventKind.Message);
        Assert.Equal("HELLO", message.Result!.Reply);
        Assert.Equal(sid, message.Result.SessionId);

        var invoked = await chat.InvokeAsync("again", sid);
        Assert.Equal("AGAIN", invoked.Reply);
        Assert.Equal(sid, invoked.SessionId);

        var history = Assert.IsType<Dictionary<string, object?>>(await chat.HistoryAsync(sid));
        Assert.Equal(sid, history["sessionId"]);
        var messages = Assert.IsAssignableFrom<IReadOnlyList<Dictionary<string, object?>>>(history["messages"]);
        Assert.Contains(messages, message => (string)message["role"]! == "user" && (string)message["text"]! == "again");
        Assert.Contains(messages, message => (string)message["role"]! == "assistant" && (string)message["text"]! == "AGAIN");
        Assert.True(await chat.DeleteSessionAsync(sid));
        var gone = Assert.IsType<Dictionary<string, object?>>(await chat.HistoryAsync(sid));
        Assert.Empty((Array)gone["messages"]!);
    }

    [Fact]
    public async Task Chat_Stream_Serializes_Turns_On_Same_Session_Id()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var order = new ConcurrentQueue<string>();
        var flow = new Flow("chat-lock");
        var prompt = flow.Input<Prompt>();
        var answer = flow.Node<Answer>(
            "answer",
            async ctx =>
            {
                var text = ctx.Value<Prompt>(prompt).Text;
                order.Enqueue("start:" + text);
                if (text == "slow")
                {
                    entered.TrySetResult();
                    await release.Task.WaitAsync(ctx.CancellationToken);
                }
                order.Enqueue("end:" + text);
                return new Answer(text);
            },
            Inputs.Of(("prompt", prompt)));
        flow.Output(answer);
        var chat = BuildChat(flow.BuildApplication());

        var first = chat.InvokeAsync("slow", "same-session");
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var second = chat.InvokeAsync("fast", "same-session");
        await Task.Delay(80);
        Assert.False(second.IsCompleted);
        release.SetResult();
        var firstResult = await first.WaitAsync(TimeSpan.FromSeconds(5));
        var secondResult = await second.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal("slow", firstResult.Reply);
        Assert.Equal("fast", secondResult.Reply);
        var sequence = order.ToArray();
        Assert.True(Array.IndexOf(sequence, "end:slow") < Array.IndexOf(sequence, "start:fast"));
    }

    [Fact]
    public async Task Chat_Turn_Errors_Degrade_To_Fallback_Reply_With_Error_Data()
    {
        var flow = new Flow("chat-error");
        var prompt = flow.Input<Prompt>();
        var answer = flow.Node<Answer>(
            "boom",
            (Func<NodeContext<Answer>, NodeOutput<Answer>>)(ctx =>
                throw new InvalidOperationException("kaboom")),
            Inputs.Of(("prompt", prompt)));
        flow.Output(answer);
        var chat = BuildChat(flow.BuildApplication());

        var result = await chat.InvokeAsync("hi", "error-session");

        Assert.Equal("No reply assembled.", result.Reply);
        Assert.False(result.Waiting);
        var data = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(result.Data);
        Assert.Contains("kaboom", data["error"]!.ToString());
    }
}
