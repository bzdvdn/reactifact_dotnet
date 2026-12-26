namespace Reactifact.ChatMcp;

/// <summary>Typed <c>[Node]</c> step for the deterministic chat flow.</summary>
internal static class ChatMcpSteps
{
    [Node]
    public static ChatReply Answer(Artifact<ChatQuestion> question)
    {
        var matches = Catalog.Default.Search(question.Data.Text);
        if (matches.Count > 0)
        {
            var match = matches[0];
            return new ChatReply($"Catalog match — {match.Id}: {match.Description}");
        }
        return new ChatReply($"Chat echo — {question.Data.Text}");
    }
}
