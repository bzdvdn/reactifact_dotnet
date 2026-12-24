namespace Reactifact.StarterAppExample;

/// <summary>Ask request body (<c>mode</c>: agent, rag or tools).</summary>
public sealed record AskRequest
{
    /// <summary>Pipeline mode (default <c>rag</c>).</summary>
    public string Mode { get; init; } = "rag";
    /// <summary>Question text.</summary>
    public string Question { get; init; } = "";
}

/// <summary>Ask response body.</summary>
public sealed record AskResponse(string Mode, string Text, IReadOnlyList<string> Sources)
{
    /// <summary>Sources list defaulting to empty.</summary>
    public IReadOnlyList<string> Sources { get; init; } = Sources ?? [];
}

/// <summary>Seed artifact shared by ask pipelines and chat.</summary>
public sealed record Question(string Text, string SessionId = "");

/// <summary>Structured agent output.</summary>
public sealed record AnswerBody(string Text);

/// <summary>Materialized RAG document.</summary>
public sealed record Doc(string Text, string Locator = "", string Title = "");

/// <summary>RAG answer with citations.</summary>
public sealed record RagAnswer(string Text, IReadOnlyList<string> Sources);

/// <summary>Chat reply artifact.</summary>
public sealed record ChatReply(string Text);
