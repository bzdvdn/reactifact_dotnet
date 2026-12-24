namespace Reactifact.ChatExampleNamespace;

/// <summary>Minimal offline multi-turn echo chat with one message model and bounded <see cref="ChatMemory"/>.</summary>
public static class ChatExample
{
    /// <summary>Number of most recent messages retained.</summary>
    public const int Keep = 4;
    /// <summary>Demo session id.</summary>
    public const string SessionId = "demo";
    /// <summary>Demo turns.</summary>
    public static readonly string[] Turns =
    [
        "what's the refund policy?",
        "and the pricing?",
        "where is my order?",
        "thanks!",
    ];

    /// <summary>Builds the echo chat flow.</summary>
    public static Flow BuildFlow()
    {
        var flow = new Flow("chat");
        var message = flow.Input<ConversationMessage>();
        var echo = flow.Node<ConversationMessage>(
            "echo",
            ctx =>
            {
                var data = ctx.Get<ConversationMessage>("message").Data;
                return data.Role != "user"
                    ? NodeOutput<ConversationMessage>.None
                    : NodeOutput.Create(
                        new ConversationMessage("assistant", $"[echo] {data.Text}", data.Turn),
                        id: $"assistant:{data.Turn}:{data.Text.Length}");
            },
            Inputs.Of(("message", message)),
            provenance: null);
        flow.Output(echo);
        return flow;
    }

    /// <summary>Builds the chat facade with bounded message memory.</summary>
    public static Chat BuildChat(ISessionStore? store = null) => new(
        BuildFlow().BuildApplication(),
        new ChatConfig
        {
            Store = store ?? new InMemorySessionStore(),
            SeedFactory = (message, _) => new ConversationMessage("user", message),
            ReplyFactory = result => result.Context.Latest<ConversationMessage>()?.Data.Text ?? "(no reply)",
            Memory = new ChatMemory { MessageTypes = [typeof(ConversationMessage)], Keep = Keep },
        });

    /// <summary>Runs the demo turns.</summary>
    public static async Task<int> RunAsync(string[] args, TextWriter output, TextWriter error)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(output);
        if (args.Contains("--help", StringComparer.OrdinalIgnoreCase))
        {
            await output.WriteLineAsync("Reactifact.ChatExample — offline echo chat with bounded memory\n\nUsage: dotnet run --project examples/Reactifact.ChatExample").ConfigureAwait(false);
            return 0;
        }
        var store = new InMemorySessionStore();
        var chat = BuildChat(store);
        foreach (var turn in Turns)
        {
            var result = await chat.InvokeAsync(turn, SessionId).ConfigureAwait(false);
            await output.WriteLineAsync($"You: {turn}").ConfigureAwait(false);
            await output.WriteLineAsync($"AI:  {result.Reply}").ConfigureAwait(false);
        }
        var context = store.Load(SessionId);
        var kept = context?.List<ConversationMessage>() ?? [];
        await output.WriteLineAsync($"\nthread kept: {kept.Count} (ChatMemory keep={Keep})").ConfigureAwait(false);
        await output.WriteLineAsync("transcript (the window that survives):").ConfigureAwait(false);
        foreach (var message in kept)
        {
            await output.WriteLineAsync($"  {message.Data.Role,9}: {message.Data.Text}").ConfigureAwait(false);
        }
        return 0;
    }
}
