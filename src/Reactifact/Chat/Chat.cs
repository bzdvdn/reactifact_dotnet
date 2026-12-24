using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading.Channels;

namespace Reactifact;

/// <summary>
/// Session-based chat facade over an <see cref="Application"/>. Each turn
/// loads the persisted context, resumes a pending question or creates the seed
/// from the user message, runs the application while republishing progress as
/// callbacks, saves the session and emits a terminal result. Turns on the same
/// session id are serialized so concurrent requests cannot race the store.
/// </summary>
public sealed class Chat
{
    private readonly Application _application;
    private readonly ChatConfig _options;
    private readonly ConcurrentDictionary<string, SessionGate> _locks = new(StringComparer.Ordinal);

    /// <summary>Creates a chat facade over an application.</summary>
    /// <param name="application">Compiled application executed per turn.</param>
    /// <param name="options">Session store, seed/reply hooks and history projection.</param>
    public Chat(Application application, ChatConfig options)
    {
        _application = application ?? throw new ArgumentNullException(nameof(application));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _options.Memory?.Validate();
    }

    /// <summary>The wrapped application.</summary>
    public Application Application => _application;

    /// <summary>Options of this chat facade.</summary>
    public ChatConfig Options => _options;

    private ISessionOwnerStore? OwnerStore => _options.OwnerStore ?? _options.Store as ISessionOwnerStore;

    private ISessionLockProvider? LockProvider => _options.LockProvider ?? _options.Store as ISessionLockProvider;

    /// <summary>
    /// Streams one turn as transport-neutral frames: session → status/tool…
    /// → message. Never throws for application-level failures in the turn; a
    /// fallback message frame is emitted instead.
    /// </summary>
    public IAsyncEnumerable<ChatEvent> StreamAsync(
        string message,
        string? sessionId = null,
        CancellationToken cancellationToken = default) =>
        StreamCoreAsync(message, sessionId, ownerId: null, cancellationToken);

    /// <summary>
    /// Streams one owner-scoped turn. When the session belongs to another
    /// owner, <see cref="SessionAccessDeniedException"/> is thrown before any
    /// frame is yielded.
    /// </summary>
    public IAsyncEnumerable<ChatEvent> StreamAsync(
        string message,
        string? sessionId,
        string? ownerId,
        CancellationToken cancellationToken = default) =>
        StreamCoreAsync(message, sessionId, ownerId, cancellationToken);

    private async IAsyncEnumerable<ChatEvent> StreamCoreAsync(
        string message,
        string? sessionId,
        string? ownerId,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        var sid = string.IsNullOrWhiteSpace(sessionId) ? Guid.NewGuid().ToString("N") : sessionId;
        using var lease = await AcquireAsync(sid, cancellationToken).ConfigureAwait(false);
        await using var distributed = await AcquireDistributedAsync(sid, cancellationToken).ConfigureAwait(false);
        await CheckAccessAsync(sid, ownerId, cancellationToken).ConfigureAwait(false);
        var channel = Channel.CreateUnbounded<ChatEvent>(new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = false,
            AllowSynchronousContinuations = false,
        });
        var producer = RunTurnAsync(sid, message, ownerId, channel.Writer, cancellationToken);
        try
        {
            yield return new ChatEvent { Kind = ChatEventKind.Session, SessionId = sid };
            await foreach (var item in channel.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
            {
                yield return item;
            }
            await producer.ConfigureAwait(false);
        }
        finally
        {
            try
            {
                await producer.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Client cancelled the stream; producer unwound and completed the channel.
            }
        }
    }

    /// <summary>Runs one turn and returns its terminal result.</summary>
    public Task<ChatTurnResult> InvokeAsync(
        string message,
        string? sessionId = null,
        CancellationToken cancellationToken = default) =>
        InvokeAsync(message, sessionId, ownerId: null, cancellationToken);

    /// <summary>Runs one owner-scoped turn and returns its terminal result.</summary>
    public async Task<ChatTurnResult> InvokeAsync(
        string message,
        string? sessionId,
        string? ownerId,
        CancellationToken cancellationToken = default)
    {
        ChatTurnResult? result = null;
        await foreach (var item in StreamAsync(message, sessionId, ownerId, cancellationToken).ConfigureAwait(false))
        {
            if (item.Kind == ChatEventKind.Message && item.Result is not null)
            {
                result = item.Result;
            }
        }
        return result ?? new ChatTurnResult(
            sessionId ?? "",
            _options.FallbackReply,
            Waiting: false,
            PendingQuestion: null,
            Hash: "",
            RunOutcome.Completed);
    }

    /// <summary>
    /// Reads the persisted session state: <see cref="ChatConfig.HistoryFactory"/>
    /// when supplied, otherwise a default projection with <c>messages</c>,
    /// <c>artifacts</c>, <c>waiting</c> and <c>pendingQuestion</c>.
    /// </summary>
    public Task<object?> HistoryAsync(string sessionId, CancellationToken cancellationToken = default) =>
        HistoryAsync(sessionId, ownerId: null, cancellationToken);

    /// <summary>Reads owner-scoped session history; denied sessions throw <see cref="SessionAccessDeniedException"/>.</summary>
    public async Task<object?> HistoryAsync(string sessionId, string? ownerId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        using var lease = await AcquireAsync(sessionId, cancellationToken).ConfigureAwait(false);
        await using var distributed = await AcquireDistributedAsync(sessionId, cancellationToken).ConfigureAwait(false);
        await CheckAccessAsync(sessionId, ownerId, cancellationToken).ConfigureAwait(false);
        var context = (await LoadSessionAsync(sessionId, cancellationToken).ConfigureAwait(false)).Context;
        if (context is null)
        {
            return new Dictionary<string, object?>
            {
                ["sessionId"] = sessionId,
                ["messages"] = Array.Empty<object>(),
                ["waiting"] = false,
                ["pendingQuestion"] = null,
                ["artifacts"] = Array.Empty<object>(),
            };
        }
        return _options.HistoryFactory?.Invoke(context) ?? BuildDefaultHistory(sessionId, context);
    }

    /// <summary>Deletes a persisted session; returns true when it existed.</summary>
    public Task<bool> DeleteSessionAsync(string sessionId, CancellationToken cancellationToken = default) =>
        DeleteSessionAsync(sessionId, ownerId: null, cancellationToken);

    /// <summary>Deletes an owner-scoped session; denied sessions throw <see cref="SessionAccessDeniedException"/>.</summary>
    public async Task<bool> DeleteSessionAsync(string sessionId, string? ownerId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        using var lease = await AcquireAsync(sessionId, cancellationToken).ConfigureAwait(false);
        await using var distributed = await AcquireDistributedAsync(sessionId, cancellationToken).ConfigureAwait(false);
        await CheckAccessAsync(sessionId, ownerId, cancellationToken).ConfigureAwait(false);
        var deleted = _options.Store is IAsyncSessionStore asyncStore
            ? await asyncStore.DeleteAsync(sessionId, cancellationToken).ConfigureAwait(false)
            : _options.Store.Delete(sessionId);
        if (OwnerStore is { } owners)
        {
            await owners.RemoveOwnerAsync(sessionId, cancellationToken).ConfigureAwait(false);
        }
        return deleted;
    }

    /// <summary>
    /// Checks whether <paramref name="ownerId"/> may access the session.
    /// Unowned sessions remain open when no owner id is supplied, and are
    /// claimed by an owner on first save. Owned sessions require matching ids.
    /// </summary>
    public async ValueTask CheckAccessAsync(string sessionId, string? ownerId = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        if (OwnerStore is not { } owners)
        {
            if (!string.IsNullOrWhiteSpace(ownerId))
            {
                throw new InvalidOperationException(
                    "owner-scoped sessions require a session store implementing ISessionOwnerStore " +
                    "or ChatConfig.OwnerStore");
            }
            return;
        }
        var owner = await owners.GetOwnerAsync(sessionId, cancellationToken).ConfigureAwait(false);
        if (owner is not null && !string.Equals(owner, ownerId, StringComparison.Ordinal))
        {
            throw new SessionAccessDeniedException(sessionId);
        }
    }

    /// <summary>Deletes a persisted session synchronously; returns true when it existed.</summary>
    public bool DeleteSession(string sessionId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        using var lease = AcquireAsync(sessionId, CancellationToken.None).AsTask().GetAwaiter().GetResult();
        return _options.Store.Delete(sessionId);
    }

    /// <summary>Deletes an owner-scoped session synchronously.</summary>
    public bool DeleteSession(string sessionId, string? ownerId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        using var lease = AcquireAsync(sessionId, CancellationToken.None).AsTask().GetAwaiter().GetResult();
        var distributed = AcquireDistributedAsync(sessionId, CancellationToken.None)
            .AsTask().GetAwaiter().GetResult();
        try
        {
            CheckAccessAsync(sessionId, ownerId).AsTask().GetAwaiter().GetResult();
            var deleted = _options.Store.Delete(sessionId);
            OwnerStore?.RemoveOwnerAsync(sessionId).AsTask().GetAwaiter().GetResult();
            return deleted;
        }
        finally
        {
            distributed.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
    }

    private async ValueTask<IAsyncDisposable> AcquireDistributedAsync(
        string sessionId, CancellationToken cancellationToken)
    {
        if (LockProvider is not { } provider)
        {
            return NoopAsyncDisposable.Instance;
        }
        return await provider.AcquireLockAsync(sessionId, cancellationToken).ConfigureAwait(false);
    }

    private async ValueTask<SessionLease> AcquireAsync(string sessionId, CancellationToken cancellationToken)
    {
        while (true)
        {
            var gate = _locks.GetOrAdd(sessionId, static _ => new SessionGate());
            if (!gate.TryRetain())
            {
                continue;
            }
            try
            {
                await gate.Semaphore.WaitAsync(cancellationToken).ConfigureAwait(false);
                return new SessionLease(this, sessionId, gate);
            }
            catch
            {
                ReleaseReference(sessionId, gate);
                throw;
            }
        }
    }

    private void ReleaseReference(string sessionId, SessionGate gate)
    {
        if (gate.ReleaseReference())
        {
            _locks.TryRemove(new KeyValuePair<string, SessionGate>(sessionId, gate));
        }
    }

    private async Task RunTurnAsync(
        string sessionId,
        string message,
        string? ownerId,
        ChannelWriter<ChatEvent> writer,
        CancellationToken cancellationToken)
    {
        try
        {
            var loaded = await LoadSessionAsync(sessionId, cancellationToken).ConfigureAwait(false);
            var existing = loaded.Context;
            var context = existing ?? new Context();
            var pending = context.LatestPendingQuestion();
            if (pending is not null)
            {
                var answer = _options.PendingAnswerFactory?.Invoke(message, pending.Data.AnswerTypeId);
                if (answer is null)
                {
                    writer.TryWrite(new ChatEvent
                    {
                        Kind = ChatEventKind.Message,
                        SessionId = sessionId,
                        Message = pending.Data.Question,
                        Result = new ChatTurnResult(
                            sessionId,
                            "",
                            Waiting: true,
                            PendingQuestion: pending.Data.Question,
                            Hash: ContextHashing.ContextHash(context),
                            RunOutcome.Completed),
                    });
                    return;
                }
                context.ResolveQuestion(pending.Id, answer);
            }
            else
            {
                context.Create(_options.SeedFactory(message, sessionId));
            }
            var progress = new WriterProgress(this, sessionId, writer);
            var runApplication = _application.WithResourceContext(
                _application.ResourceContext with
                {
                    SessionId = sessionId,
                    OwnerId = ownerId ?? _application.ResourceContext.OwnerId,
                });
            var result = await runApplication
                .RunAsync(context, budget: null, progress: progress, cancellationToken: cancellationToken)
                .ConfigureAwait(false);
            if (_options.Memory is { } memory)
            {
                await ApplyMemoryAsync(context, memory, cancellationToken).ConfigureAwait(false);
            }
            await SaveSessionAsync(sessionId, context, loaded, cancellationToken).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(ownerId) && OwnerStore is { } owners &&
                !await owners.TryClaimOwnerAsync(sessionId, ownerId, cancellationToken).ConfigureAwait(false))
            {
                throw new SessionAccessDeniedException(sessionId);
            }
            var waiting = context.LatestPendingQuestion();
            var turn = new ChatTurnResult(
                sessionId,
                _options.ReplyFactory(result),
                waiting is not null,
                waiting?.Data.Question,
                result.Hash,
                result.Outcome,
                _options.DataFactory?.Invoke(result));
            writer.TryWrite(new ChatEvent
            {
                Kind = ChatEventKind.Message,
                SessionId = sessionId,
                Message = turn.Reply,
                Result = turn,
            });
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            var errorData = new Dictionary<string, object?>
            {
                ["error"] = _options.ExposeErrorDetails ? ex.Message : "turn_failed",
            };
            if (ex is SessionConcurrencyException)
            {
                errorData["error_code"] = "session_conflict";
            }
            var fallback = new ChatTurnResult(
                sessionId,
                _options.FallbackReply,
                Waiting: false,
                PendingQuestion: null,
                Hash: "",
                RunOutcome.Completed,
                errorData);
            writer.TryWrite(new ChatEvent
            {
                Kind = ChatEventKind.Message,
                SessionId = sessionId,
                Message = _options.FallbackReply,
                Result = fallback,
            });
        }
        finally
        {
            writer.TryComplete();
        }
    }

    private async ValueTask<(Context? Context, long Revision, bool Concurrent)> LoadSessionAsync(
        string sessionId, CancellationToken cancellationToken)
    {
        switch (_options.Store)
        {
            case IAsyncConcurrentSessionStore asyncConcurrent:
                {
                    var (context, revision) = await asyncConcurrent
                        .LoadVersionedAsync(sessionId, cancellationToken).ConfigureAwait(false);
                    return (context, revision, true);
                }
            case IConcurrentSessionStore concurrent:
                {
                    var context = concurrent.LoadVersioned(sessionId, out var revision);
                    return (context, revision, true);
                }
            case IAsyncSessionStore asyncStore:
                {
                    var context = await asyncStore.LoadAsync(sessionId, cancellationToken).ConfigureAwait(false);
                    return (context, 0, false);
                }
            default:
                return (_options.Store.Load(sessionId), 0, false);
        }
    }

    private async ValueTask SaveSessionAsync(
        string sessionId,
        Context context,
        (Context? Context, long Revision, bool Concurrent) loaded,
        CancellationToken cancellationToken)
    {
        var expectedRevision = loaded.Context is null ? (long?)null : loaded.Revision;
        if (_options.Store is IAsyncConcurrentSessionStore asyncConcurrent)
        {
            var (saved, _) = await asyncConcurrent
                .TrySaveAsync(sessionId, context, expectedRevision, cancellationToken).ConfigureAwait(false);
            if (!saved)
            {
                throw new SessionConcurrencyException(sessionId);
            }
            return;
        }
        if (_options.Store is IConcurrentSessionStore concurrent)
        {
            if (!concurrent.TrySave(sessionId, context, expectedRevision, out _))
            {
                throw new SessionConcurrencyException(sessionId);
            }
            return;
        }
        if (_options.Store is IAsyncSessionStore asyncStore)
        {
            await asyncStore.SaveAsync(sessionId, context, cancellationToken).ConfigureAwait(false);
            return;
        }
        _options.Store.Save(sessionId, context);
    }

    private ChatEvent? MapProgress(string sessionId, ProgressEvent progress)
    {
        ChatEventKind kind;
        if (progress.Kind == ProgressKind.Tool)
        {
            kind = ChatEventKind.Tool;
        }
        else if (progress.Kind is ProgressKind.Status or ProgressKind.Agent ||
                 !string.IsNullOrWhiteSpace(progress.Message) ||
                 progress.Kind == ProgressKind.NodeStarted)
        {
            kind = ChatEventKind.Status;
        }
        else
        {
            return null;
        }
        var text = progress.Message;
        if (string.IsNullOrWhiteSpace(text) && progress.Kind == ProgressKind.NodeStarted)
        {
            text = $"Running {progress.Node}…";
        }
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }
        return new ChatEvent
        {
            Kind = kind,
            SessionId = sessionId,
            Message = text,
            Data = progress.Data ?? new Dictionary<string, object?>(),
            SourceKind = KindName(progress.Kind),
        };
    }

    private async Task ApplyMemoryAsync(Context context, ChatMemory memory, CancellationToken cancellationToken)
    {
        if (memory.MessageTypes.Count == 0)
        {
            return;
        }
        var messageArtifacts = context.ListAll()
            .Where(artifact => memory.MessageTypes.Any(type => type.IsAssignableFrom(artifact.DataType)))
            .ToList();
        if (memory.Keep is not { } keep || messageArtifacts.Count <= keep)
        {
            return;
        }
        var stale = messageArtifacts.Take(messageArtifacts.Count - keep).ToArray();
        string? digestText = null;
        if (memory.Summarize is not null)
        {
            var previous = context.Get(memory.DigestId);
            var previousText = previous is not null && ChatTranscript.TryGetText(previous.Data, out var text) ? text : "";
            digestText = await memory.Summarize(
                _application.Resources, previousText, stale, cancellationToken).ConfigureAwait(false);
        }
        var patch = new Patch { Author = "chat-memory" };
        if (memory.Summarize is not null)
        {
            var summary = digestText ?? "";
            patch.Operations.Add(new CreateOperation(
                memory.DigestId,
                memory.BuildSummary?.Invoke(summary) ?? new ChatDigest(summary)));
        }
        foreach (var artifact in stale)
        {
            patch.Operations.Add(new DeleteOperation(artifact.Id));
        }
        context.ApplyPatch(patch);
    }

    private object BuildDefaultHistory(string sessionId, Context context)
    {
        var inputTypes = _application.Pipeline.InputTypes;
        var seedType = inputTypes.Count == 1 ? inputTypes[0] : null;
        var transcript = ChatTranscript.FromContext(context, seedType);
        var state = transcript.ToState();
        var artifacts = context.ListAll().Select(artifact => new Dictionary<string, object?>
        {
            ["id"] = artifact.Id,
            ["type"] = artifact.TypeId,
            ["version"] = artifact.Version,
            ["sha256"] = artifact.ContentHash,
            ["data"] = artifact.Data,
        }).ToArray();
        state["sessionId"] = sessionId;
        state["artifacts"] = artifacts;
        state["hash"] = ContextHashing.ContextHash(context);
        return state;
    }

    private static string KindName(ProgressKind kind) => kind switch
    {
        ProgressKind.RunStarted => "run_start",
        ProgressKind.Status => "status",
        ProgressKind.Agent => "agent",
        ProgressKind.Tool => "tool",
        ProgressKind.RunCompleted => "run_end",
        ProgressKind.NodeStarted => "node_start",
        ProgressKind.NodeCompleted => "node_end",
        ProgressKind.GenerationStarted => "generation_start",
        ProgressKind.GenerationCompleted => "generation_end",
        _ => kind.ToString().ToLowerInvariant(),
    };

    private sealed class WriterProgress(Chat chat, string sessionId, ChannelWriter<ChatEvent> writer)
        : IProgress<ProgressEvent>
    {
        public void Report(ProgressEvent value)
        {
            if (chat.MapProgress(sessionId, value) is { } item)
            {
                writer.TryWrite(item);
            }
        }
    }

    private sealed class NoopAsyncDisposable : IAsyncDisposable
    {
        public static readonly NoopAsyncDisposable Instance = new();

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class SessionGate
    {
        private readonly object _sync = new();
        private int _references;
        private bool _removed;

        public SemaphoreSlim Semaphore { get; } = new(1, 1);

        public bool TryRetain()
        {
            lock (_sync)
            {
                if (_removed)
                {
                    return false;
                }
                _references++;
                return true;
            }
        }

        public bool ReleaseReference()
        {
            lock (_sync)
            {
                _references--;
                if (_references == 0)
                {
                    _removed = true;
                    return true;
                }
                return false;
            }
        }
    }

    private sealed class SessionLease(Chat owner, string sessionId, SessionGate gate) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            gate.Semaphore.Release();
            owner.ReleaseReference(sessionId, gate);
        }
    }
}
