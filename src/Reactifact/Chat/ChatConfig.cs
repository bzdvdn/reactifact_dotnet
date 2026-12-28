namespace Reactifact;

/// <summary>Configuration for the core session-based <see cref="Chat"/> facade.</summary>
public sealed class ChatConfig
{
    /// <summary>Session store used to persist context snapshots between turns.</summary>
    public ISessionStore Store { get; init; } = new InMemorySessionStore();

    /// <summary>
    /// Optional owner registry when <see cref="Store"/> does not implement
    /// <see cref="ISessionOwnerStore"/>. Defaults to using the store itself.
    /// </summary>
    public ISessionOwnerStore? OwnerStore { get; init; }

    /// <summary>
    /// Optional cross-instance session lock provider. Defaults to the store
    /// when it implements <see cref="ISessionLockProvider"/>. Multi-instance
    /// deployments with <see cref="OwnerStore"/> should configure this (or use a
    /// store that implements <see cref="ISessionLockProvider"/>) so ownership
    /// checks and saves are serialized across processes.
    /// </summary>
    public ISessionLockProvider? LockProvider { get; init; }

    /// <summary>Builds the seed artifact for a new user message (receives message and session id).</summary>
    public required Func<string, string, object> SeedFactory { get; init; }

    /// <summary>Optional answer bridge for a pending question; return null to keep waiting.</summary>
    public Func<string, string, object?>? PendingAnswerFactory { get; init; }

    /// <summary>Projects a finished run into reply text for the terminal frame.</summary>
    public Func<RunResult, string> ReplyFactory { get; init; } =
        result => result.Context.ListAll().LastOrDefault()?.Data?.ToString() ?? "";

    /// <summary>Optional projection of a finished run into UI state carried as <see cref="ChatTurnResult.Data"/>.</summary>
    public Func<RunResult, object?>? DataFactory { get; init; }

    /// <summary>Optional projection of a persisted session context returned by history/runs endpoints.</summary>
    public Func<IReadOnlyContext, object?>? HistoryFactory { get; init; }

    /// <summary>Optional bounded conversation-memory policy applied after each turn.</summary>
    public ChatMemory? Memory { get; init; }

    /// <summary>Reply used when a turn fails before producing a terminal result.</summary>
    public string FallbackReply { get; init; } = "No reply assembled.";

    /// <summary>
    /// Whether terminal error data includes the exception message. Set to
    /// false in HTTP adapters to avoid leaking internal details to clients.
    /// </summary>
    public bool ExposeErrorDetails { get; init; } = true;

    /// <summary>Maximum accepted HTTP request body size in bytes; used by HTTP adapters (default 1 MiB).</summary>
    public long MaxRequestBodyBytes { get; init; } = 1024 * 1024;

    /// <summary>
    /// Maximum buffered frames for <see cref="Chat.StreamAsync(string, string?, CancellationToken, IReadOnlyDictionary{string, object?}?)"/>
    /// (default 256). When the consumer is slower, transient progress frames are
    /// dropped instead of queueing without bound; the terminal message frame is
    /// always awaited.
    /// </summary>
    public int StreamBufferCapacity { get; init; } = 256;

    /// <summary>
    /// Maximum time to wait for the turn producer to unwind after a streaming
    /// enumerator is disposed or its consumer cancels (default 2 seconds). This
    /// prevents an abort from hanging forever when a step ignores its
    /// cancellation token.
    /// </summary>
    public TimeSpan StreamShutdownGrace { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>
    /// Optional allow-list of progress kinds forwarded as chat status/tool
    /// frames (Python <c>ChatEngine.status_kinds</c>). Null keeps the legacy
    /// behaviour: Status/Agent/NodeStarted and any progress with a message.
    /// </summary>
    public IReadOnlyCollection<ProgressKind>? StatusKinds { get; init; }

    /// <summary>Optional additional predicate over progress events before mapping to chat frames.</summary>
    public Func<ProgressEvent, bool>? ProgressFilter { get; init; }
}
