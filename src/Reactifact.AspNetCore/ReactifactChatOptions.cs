namespace Reactifact.AspNetCore;

/// <summary>Options for session-based HTTP chat endpoints.</summary>
public sealed class ReactifactChatOptions
{
    /// <summary>Maps one user message to the seed artifact for a new turn.</summary>
    public required Func<string, object> SeedFactory { get; init; }

    /// <summary>Builds the assistant reply text from a finished run.</summary>
    public Func<RunResult, string> ReplyFactory { get; init; } =
        result => result.Context.ListAll().LastOrDefault()?.Data?.ToString() ?? "";

    /// <summary>Session store used to persist contexts between turns.</summary>
    public ISessionStore Store { get; init; } = new InMemorySessionStore();

    /// <summary>Optional projection of run results into a JSON-serializable state payload for UIs.</summary>
    public Func<RunResult, object?>? DataFactory { get; init; }

    /// <summary>Optional projection of a persisted session context returned by <c>GET /api/runs/{id}</c>.</summary>
    public Func<IReadOnlyContext, object?>? HistoryFactory { get; init; }

    /// <summary>
    /// Optional factory answering a pending human question: receives the user
    /// message and the expected answer type id; return the typed answer or null
    /// to keep waiting.
    /// </summary>
    public Func<string, string, object?>? PendingAnswerFactory { get; init; }

    /// <summary>Optional route prefix for chat endpoints.</summary>
    public string PathPrefix { get; init; } = "";
}

/// <summary>Request body for <c>POST /chat</c>.</summary>
/// <param name="SessionId">Chat session id.</param>
/// <param name="Message">User message for this turn.</param>
public sealed record ChatRequest(string SessionId, string Message);

/// <summary>Response body for <c>POST /chat</c>.</summary>
public sealed record ChatReply(
    string SessionId,
    string Reply,
    bool Waiting,
    string? PendingQuestion,
    string Hash,
    RunOutcome Outcome,
    object? Data = null);

/// <summary>Response body for <c>GET /chat/history/{sessionId}</c>.</summary>
public sealed record ChatHistory(string SessionId, IReadOnlyList<ArtifactResponse> Artifacts);
