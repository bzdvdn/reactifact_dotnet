namespace Reactifact;

/// <summary>One frame of a transport-neutral chat turn.</summary>
public sealed record ChatEvent
{
    /// <summary>Frame kind.</summary>
    public ChatEventKind Kind { get; init; }

    /// <summary>Resolved chat session id.</summary>
    public string SessionId { get; init; } = "";

    /// <summary>Status text for status/tool frames, or empty.</summary>
    public string Message { get; init; } = "";

    /// <summary>Terminal turn result when <see cref="Kind"/> is <see cref="ChatEventKind.Message"/>.</summary>
    public ChatTurnResult? Result { get; init; }

    /// <summary>Structured progress/tool details copied from <see cref="ProgressEvent.Data"/>.</summary>
    public IReadOnlyDictionary<string, object?> Data { get; init; } =
        new Dictionary<string, object?>(StringComparer.Ordinal);

    /// <summary>Original progress kind name, for example <c>agent</c>, <c>tool</c> or <c>status</c>.</summary>
    public string SourceKind { get; init; } = "";
}
