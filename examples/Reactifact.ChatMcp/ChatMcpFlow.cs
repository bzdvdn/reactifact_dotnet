namespace Reactifact.ChatMcp;

/// <summary>Typed Flow and session-backed <see cref="Chat"/> over the demo catalog.</summary>
public static class ChatMcpFlow
{
    /// <summary>Builds the typed chat flow.</summary>
    public static Flow BuildFlow()
    {
        var flow = new Flow("chat-mcp-chat");
        var question = flow.Input<ChatQuestion>("question");
        var reply = flow.Node<ChatReply>(
            "answer-chat",
            ChatMcpSteps.Answer,
            Inputs.Of(("question", question)),
            provenance: null);
        flow.Output(reply);
        return flow;
    }

    /// <summary>Builds the chat application scoped to the <c>chat</c> trace scope.</summary>
    public static Application BuildApplication(ITraceStore? traceStore = null) =>
        BuildFlow().BuildApplication(new RunConfig
        {
            Traces = true,
            TraceStore = traceStore,
            Budget = new Budget { MaxRuns = 20 },
        }).WithResourceContext(new ResourceContext
        {
            Request = new Dictionary<string, object?>
            {
                ["scope"] = ChatMcpExample.ChatScope,
                ["workspace_id"] = ChatMcpExample.ChatScope,
            },
        });

    /// <summary>Creates a session-backed <see cref="Chat"/> scoped to <c>chat</c>.</summary>
    public static Chat BuildChat(
        ISessionStore? store = null,
        ITraceStore? traceStore = null) =>
        new(BuildApplication(traceStore), new ChatConfig
        {
            Store = store ?? new InMemorySessionStore(),
            SeedFactory = (message, _) => new ChatQuestion(message),
            ReplyFactory = result => result.Context.Latest<ChatReply>()?.Data.Text ?? "No reply.",
            DataFactory = State,
            HistoryFactory = History,
        });

    /// <summary>Dashboard columns: question from the node read, reply from the node write.</summary>
    public static IReadOnlyList<TraceColumn> ChatTraceColumns() =>
    [
        new TraceColumn
        {
            Label = "Question",
            Field = "text",
            Agent = "answer-chat",
            Type = ArtifactTypes.IdOf(typeof(ChatQuestion)),
            Direction = TraceColumnDirection.Read,
            Scope = TraceColumnScope.Run,
        },
        new TraceColumn
        {
            Label = "Reply",
            Field = "text",
            Agent = "answer-chat",
            Type = ArtifactTypes.IdOf(typeof(ChatReply)),
            Direction = TraceColumnDirection.Write,
            Scope = TraceColumnScope.Run,
        },
    ];

    /// <summary>UI state projection for the latest turn.</summary>
    public static object State(RunResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        var context = result.Context;
        return new Dictionary<string, object?>
        {
            ["messages"] = Messages(context),
            ["reply"] = context.Latest<ChatReply>()?.Data.Text ?? "",
            ["scope"] = ChatMcpExample.ChatScope,
        };
    }

    /// <summary>Persisted transcript projection for history/runs endpoints.</summary>
    public static object History(IReadOnlyContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return new Dictionary<string, object?>
        {
            ["messages"] = Messages(context),
            ["scope"] = ChatMcpExample.ChatScope,
        };
    }

    private static Dictionary<string, object?>[] Messages(IReadOnlyContext context)
    {
        var messages = new List<Dictionary<string, object?>>();
        foreach (var artifact in context.ListAll())
        {
            switch (artifact.Data)
            {
                case ChatQuestion question:
                    messages.Add(new Dictionary<string, object?> { ["role"] = "user", ["text"] = question.Text });
                    break;
                case ChatReply reply:
                    messages.Add(new Dictionary<string, object?> { ["role"] = "assistant", ["text"] = reply.Text });
                    break;
            }
        }
        return messages.ToArray();
    }
}
