namespace Reactifact;

/// <summary>Typed transcript reconstructed from a chat session's context.</summary>
public sealed record ChatTranscript
{
    /// <summary>Messages in creation order, plus the pending question when waiting.</summary>
    public IReadOnlyList<ChatTranscriptMessage> Messages { get; init; } = [];

    /// <summary>True when the session has an unanswered human question.</summary>
    public bool Waiting { get; init; }

    /// <summary>Latest pending question text, when waiting.</summary>
    public string? PendingQuestion { get; init; }

    /// <summary>Reconstructs a transcript from a context snapshot.</summary>
    /// <param name="context">Read-only context snapshot.</param>
    /// <param name="userMessageType">Artifact type treated as user messages; other text artifacts are assistant messages.</param>
    public static ChatTranscript FromContext(IReadOnlyContext context, Type? userMessageType = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        var messages = new List<ChatTranscriptMessage>();
        foreach (var artifact in context.ListAll())
        {
            if (!TryGetText(artifact.Data, out var text))
            {
                continue;
            }
            var isUser = userMessageType is not null && artifact.DataType == userMessageType;
            messages.Add(new ChatTranscriptMessage(isUser ? "user" : "assistant", text, artifact.Id));
        }
        var pending = context.LatestPendingQuestion();
        if (pending is not null)
        {
            messages.Add(new ChatTranscriptMessage(
                "assistant",
                pending.Data.Question,
                ArtifactId: pending.Id,
                Waiting: true,
                QuestionId: pending.Id));
        }
        return new ChatTranscript
        {
            Messages = messages,
            Waiting = pending is not null,
            PendingQuestion = pending?.Data.Question,
        };
    }

    /// <summary>Returns a JSON-serializable state dictionary for HTTP history endpoints.</summary>
    public Dictionary<string, object?> ToState() => new()
    {
        ["messages"] = Messages.Select(message => new Dictionary<string, object?>
        {
            ["role"] = message.Role,
            ["text"] = message.Text,
            ["artifactId"] = message.ArtifactId,
            ["waiting"] = message.Waiting,
            ["questionId"] = message.QuestionId,
        }).ToArray(),
        ["waiting"] = Waiting,
        ["pendingQuestion"] = PendingQuestion,
    };

    internal static bool TryGetText(object? data, out string text)
    {
        text = "";
        if (data is null)
        {
            return false;
        }
        if (data is string direct)
        {
            text = direct;
            return true;
        }
        var property = data.GetType().GetProperty("Text");
        if (property is null || property.PropertyType != typeof(string) || !property.CanRead)
        {
            return false;
        }
        text = property.GetValue(data) as string ?? "";
        return true;
    }
}
