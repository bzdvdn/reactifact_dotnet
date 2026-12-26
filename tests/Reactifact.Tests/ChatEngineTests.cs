using System.Collections.Concurrent;
using Reactifact;

namespace Reactifact.Tests;

public class ChatEngineTests
{
    private sealed record Prompt(string Text);
    private sealed record Answer(string Text);

    private sealed class RecordingLockProvider : ISessionLockProvider
    {
        public int Acquisitions;

        public ValueTask<IAsyncDisposable> AcquireLockAsync(string sessionId,
            CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref Acquisitions);
            return ValueTask.FromResult<IAsyncDisposable>(NoopAsyncDisposable.Instance);
        }
    }

    private sealed class NoopAsyncDisposable : IAsyncDisposable
    {
        public static readonly NoopAsyncDisposable Instance = new();
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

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
    public async Task Chat_Sync_DeleteSession_Acquires_Distributed_Lock()
    {
        var flow = new Flow("chat-sync-delete-lock");
        var prompt = flow.Input<Prompt>();
        var answer = flow.Node<Answer>(
            "answer",
            ctx => new Answer(ctx.Value<Prompt>(prompt).Text),
            Inputs.Of(("prompt", prompt)));
        flow.Output(answer);
        var locks = new RecordingLockProvider();
        var chat = new Chat(flow.BuildApplication(), new ChatConfig
        {
            Store = new InMemorySessionStore(),
            LockProvider = locks,
            SeedFactory = (message, _) => new Prompt(message),
            ReplyFactory = result => result.Latest<Answer>()?.Data.Text ?? "",
        });
        await chat.InvokeAsync("hello", "sid");
        var before = Volatile.Read(ref locks.Acquisitions);

        Assert.True(chat.DeleteSession("sid"));
        Assert.True(Volatile.Read(ref locks.Acquisitions) > before);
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

    [Fact]
    public async Task Chat_Memory_KeepCommits_Compacts_Persisted_Session_History()
    {
        var flow = new Flow("chat-retention");
        var prompt = flow.Input<Prompt>();
        var answer = flow.Node<Answer>(
            "answer",
            ctx => new Answer(ctx.Value<Prompt>(prompt).Text),
            Inputs.Of(("prompt", prompt)));
        flow.Output(answer);
        var store = new InMemorySessionStore();
        var chat = new Chat(flow.BuildApplication(), new ChatConfig
        {
            Store = store,
            SeedFactory = (message, _) => new Prompt(message),
            ReplyFactory = result => result.Latest<Answer>()?.Data.Text ?? "",
            Memory = new ChatMemory
            {
                KeepCommits = 2,
                KeepVersionsPerArtifact = 1,
            },
        });

        for (var i = 0; i < 5; i++)
        {
            await chat.InvokeAsync($"message {i}", "retention-session");
        }

        var persisted = store.Load("retention-session");
        Assert.NotNull(persisted);
        Assert.True(persisted!.BaseVersion > 0);
        Assert.Equal(2, persisted.Commits.Count);
        Assert.Equal(persisted.Version - persisted.BaseVersion, persisted.Commits.Count);
        Assert.Equal("message 4", persisted.Latest<Answer>()!.Data.Text);
    }

    [Fact]
    public async Task Chat_Stream_Bounds_Progress_Buffer_And_Still_Delivers_Terminal()
    {
        var flow = new Flow("chat-bounded");
        var prompt = flow.Input<Prompt>();
        var answer = flow.Node<Answer>(
            "answer",
            ctx =>
            {
                for (var i = 0; i < 200; i++)
                {
                    ctx.Progress($"step {i}", ProgressKind.Status);
                }
                return new Answer(ctx.Value<Prompt>(prompt).Text);
            },
            Inputs.Of(("prompt", prompt)));
        flow.Output(answer);
        var chat = new Chat(flow.BuildApplication(), new ChatConfig
        {
            Store = new InMemorySessionStore(),
            SeedFactory = (message, _) => new Prompt(message),
            ReplyFactory = result => result.Require<Answer>().Data.Text,
            StreamBufferCapacity = 2,
        });

        var enumerator = chat.StreamAsync("hello", "bounded-buffer").GetAsyncEnumerator();
        try
        {
            Assert.True(await enumerator.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.Equal(ChatEventKind.Session, enumerator.Current.Kind);
            await Task.Delay(80);
            var rest = new List<ChatEvent>();
            while (await enumerator.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5)))
            {
                rest.Add(enumerator.Current);
            }
            var terminal = Assert.Single(rest, item => item.Kind == ChatEventKind.Message);
            Assert.Equal("hello", terminal.Result!.Reply);
            Assert.True(rest.Count(item => item.Kind == ChatEventKind.Status) <= 2);
        }
        finally
        {
            await enumerator.DisposeAsync();
        }
    }
}

public class ChatMemoryAndTranscriptTests
{
    private sealed record Prompt(string Text);
    private sealed record Answer(string Text);

    private static Flow BuildEchoFlow()
    {
        var flow = new Flow("chat-memory");
        var prompt = flow.Input<Prompt>();
        var answer = flow.Node<Answer>(
            "answer",
            ctx => new Answer(ctx.Value<Prompt>(prompt).Text.ToUpperInvariant()),
            Inputs.Of(("prompt", prompt)));
        flow.Output(answer);
        return flow;
    }

    [Fact]
    public async Task Chat_Memory_Prunes_Old_Message_Artifacts_And_Keeps_Window()
    {
        var store = new InMemorySessionStore();
        var chat = new Chat(BuildEchoFlow().BuildApplication(), new ChatConfig
        {
            Store = store,
            SeedFactory = (message, _) => new Prompt(message),
            ReplyFactory = result => result.Latest<Answer>()?.Data.Text ?? "",
            Memory = new ChatMemory
            {
                MessageTypes = [typeof(Prompt), typeof(Answer)],
                Keep = 2,
            },
        });

        await chat.InvokeAsync("first", "mem-1");
        await chat.InvokeAsync("second", "mem-1");

        var context = store.Load("mem-1")!;
        Assert.Equal("second", Assert.Single(context.List<Prompt>()).Data.Text);
        Assert.Equal("SECOND", Assert.Single(context.List<Answer>()).Data.Text);
        var history = Assert.IsType<Dictionary<string, object?>>(await chat.HistoryAsync("mem-1"));
        var messages = Assert.IsAssignableFrom<IReadOnlyList<Dictionary<string, object?>>>(history["messages"]);
        Assert.Equal(2, messages.Count);
        Assert.Equal("second", messages[0]["text"]);
        Assert.Equal("SECOND", messages[1]["text"]);
    }

    [Fact]
    public async Task Chat_Memory_Rolls_Pruned_Messages_Into_Digest_And_Passes_Previous_Digest()
    {
        var store = new InMemorySessionStore();
        var calls = new List<(string Previous, int Stale, string[] Texts)>();
        var chat = new Chat(BuildEchoFlow().BuildApplication(), new ChatConfig
        {
            Store = store,
            SeedFactory = (message, _) => new Prompt(message),
            ReplyFactory = result => result.Latest<Answer>()?.Data.Text ?? "",
            Memory = new ChatMemory
            {
                MessageTypes = [typeof(Prompt), typeof(Answer)],
                Keep = 2,
                DigestId = "conversation-digest",
                Summarize = (_, previous, stale, _) =>
                {
                    calls.Add((previous, stale.Count, stale.Select(a => a.Data.ToString() ?? "").ToArray()));
                    return ValueTask.FromResult<string?>(previous.Length == 0 ? "first digest" : previous + "+more");
                },
            },
        });

        await chat.InvokeAsync("one", "mem-2");
        await chat.InvokeAsync("two", "mem-2");
        var afterTwo = store.Load("mem-2")!;
        Assert.Equal("first digest", afterTwo.Require<ChatDigest>("conversation-digest").Data.Text);
        Assert.Null(afterTwo.Get<Prompt>("first"));
        Assert.NotNull(afterTwo.Latest<Prompt>());

        await chat.InvokeAsync("three", "mem-2");

        var afterThree = store.Load("mem-2")!;
        Assert.Equal("first digest+more", afterThree.Require<ChatDigest>("conversation-digest").Data.Text);
        Assert.Equal(2, calls.Count);
        Assert.Equal("", calls[0].Previous);
        Assert.Equal(2, calls[0].Stale);
        Assert.Equal("first digest", calls[1].Previous);
        Assert.Equal(2, calls[1].Stale);
        Assert.Equal("three", Assert.Single(afterThree.List<Prompt>()).Data.Text);
    }

    [Fact]
    public async Task Chat_Memory_Validates_Configuration()
    {
        var app = BuildEchoFlow().BuildApplication();
        Assert.Throws<InvalidOperationException>(() => new Chat(app, new ChatConfig
        {
            SeedFactory = (message, _) => new Prompt(message),
            Memory = new ChatMemory(),
        }));
        Assert.Throws<InvalidOperationException>(() => new Chat(app, new ChatConfig
        {
            SeedFactory = (message, _) => new Prompt(message),
            Memory = new ChatMemory { Keep = 2 },
        }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Chat(app, new ChatConfig
        {
            SeedFactory = (message, _) => new Prompt(message),
            Memory = new ChatMemory { Keep = -1, MessageTypes = [typeof(Prompt)] },
        }));
    }

    [Fact]
    public async Task ChatTranscript_Reconstructs_User_Assistant_And_Pending_Question()
    {
        var flow = new Flow("chat-transcript");
        var prompt = flow.Input<Prompt>();
        var ask = flow.Node<Answer>(
            "ask",
            ctx => NodeOutput.Human<Answer>("Approve?", QuestionKind.Approval),
            Inputs.Of(("prompt", prompt)));
        flow.Output(ask);
        var store = new InMemorySessionStore();
        var chat = new Chat(flow.BuildApplication(), new ChatConfig
        {
            Store = store,
            SeedFactory = (message, _) => new Prompt(message),
        });
        var result = await chat.InvokeAsync("question", "transcript-1");
        Assert.True(result.Waiting);

        var transcript = ChatTranscript.FromContext(store.Load("transcript-1")!, typeof(Prompt));

        Assert.True(transcript.Waiting);
        Assert.Equal("Approve?", transcript.PendingQuestion);
        Assert.Equal(2, transcript.Messages.Count);
        Assert.Equal("user", transcript.Messages[0].Role);
        Assert.Equal("question", transcript.Messages[0].Text);
        Assert.Equal("assistant", transcript.Messages[1].Role);
        Assert.True(transcript.Messages[1].Waiting);
        Assert.Equal("Approve?", transcript.Messages[1].Text);
        Assert.NotNull(transcript.Messages[1].QuestionId);
        var state = transcript.ToState();
        Assert.Equal(true, state["waiting"]);
        Assert.Equal("Approve?", state["pendingQuestion"]);
        var messages = Assert.IsAssignableFrom<IReadOnlyList<Dictionary<string, object?>>>(state["messages"]);
        Assert.Equal(2, messages.Count);
        Assert.Equal(true, messages[1]["waiting"]);
    }
}
