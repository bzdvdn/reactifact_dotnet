namespace Reactifact.DevOps;

/// <summary>
/// Assistant composition shared by the console and web transports: application
/// build, chat configuration and the canonical seed/reply hooks (mirrors the
/// Python <c>assistant.py</c> module).
/// </summary>
public static class DevOpsAssistant
{
    /// <summary>Fallback reply when a turn produced no usable answer.</summary>
    public const string FallbackReply = "Failed to assemble the answer. Try rephrasing the question.";

    /// <summary>Builds the DevOps application with chat-friendly run defaults.</summary>
    public static Application BuildApplication(
        RuntimeResources resources,
        ITraceStore? traceStore = null,
        Budget? budget = null,
        Flow? flow = null) =>
        DevOpsFlow.BuildApplication(resources, traceStore, budget, flow);

    /// <summary>Builds the canonical chat configuration for a resource scope.</summary>
    public static ChatConfig ChatConfig(ISessionStore store, RuntimeResources resources) => new()
    {
        Store = store,
        SeedFactory = (message, sessionId) => DevOpsChat.Seed(message, sessionId, resources),
        PendingAnswerFactory = DevOpsChat.PendingAnswer,
        ReplyFactory = DevOpsChat.Reply,
        DataFactory = DevOpsChat.State,
        HistoryFactory = DevOpsChat.State,
        Memory = new ChatMemory
        {
            MessageTypes = [typeof(UserMsg), typeof(ChatReply)],
            Keep = 500,
        },
    };

    /// <summary>Creates a chat facade over the application for one transport/store.</summary>
    public static Chat CreateChat(Application application, ISessionStore store, RuntimeResources resources) =>
        new(application, ChatConfig(store, resources));
}
