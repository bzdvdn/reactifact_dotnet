using System.Runtime.CompilerServices;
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
    private readonly ChatTurnExecutor _turns;
    private readonly KeyedAsyncLock _locks = new();

    /// <summary>Creates a chat facade over an application.</summary>
    /// <param name="application">Compiled application executed per turn.</param>
    /// <param name="options">Session store, seed/reply hooks and history projection.</param>
    public Chat(Application application, ChatConfig options)
    {
        _application = application ?? throw new ArgumentNullException(nameof(application));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        if (_options.StreamBufferCapacity < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "StreamBufferCapacity must be positive");
        }
        if (_options.StreamShutdownGrace < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "StreamShutdownGrace must be non-negative");
        }
        _options.Memory?.Validate();
        _turns = new ChatTurnExecutor(_application, _options);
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
    /// fallback message frame is emitted instead. Transient progress frames are
    /// dropped when the consumer is slower than <see cref="ChatConfig.StreamBufferCapacity"/>;
    /// the terminal message frame is always awaited.
    /// </summary>
    public IAsyncEnumerable<ChatEvent> StreamAsync(
        string message,
        string? sessionId = null,
        CancellationToken cancellationToken = default,
        IReadOnlyDictionary<string, object?>? request = null) =>
        StreamCoreAsync(message, sessionId, ownerId: null, cancellationToken, request);

    /// <summary>
    /// Streams one owner-scoped turn. When the session belongs to another
    /// owner, <see cref="SessionAccessDeniedException"/> is thrown before any
    /// frame is yielded.
    /// </summary>
    public IAsyncEnumerable<ChatEvent> StreamAsync(
        string message,
        string? sessionId,
        string? ownerId,
        CancellationToken cancellationToken = default,
        IReadOnlyDictionary<string, object?>? request = null) =>
        StreamCoreAsync(message, sessionId, ownerId, cancellationToken, request);

    private async IAsyncEnumerable<ChatEvent> StreamCoreAsync(
        string message,
        string? sessionId,
        string? ownerId,
        [EnumeratorCancellation] CancellationToken cancellationToken,
        IReadOnlyDictionary<string, object?>? request)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        var sid = string.IsNullOrWhiteSpace(sessionId) ? Guid.NewGuid().ToString("N") : sessionId;
        var lease = await _locks.AcquireAsync(sid, cancellationToken).ConfigureAwait(false);
        IAsyncDisposable distributed;
        try
        {
            distributed = await AcquireDistributedAsync(sid, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            lease.Dispose();
            throw;
        }
        try
        {
            await CheckAccessAsync(sid, ownerId, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await distributed.DisposeAsync().ConfigureAwait(false);
            lease.Dispose();
            throw;
        }
        var channel = Channel.CreateBounded<ChatEvent>(new BoundedChannelOptions(_options.StreamBufferCapacity)
        {
            SingleReader = true,
            SingleWriter = false,
            AllowSynchronousContinuations = false,
            FullMode = BoundedChannelFullMode.Wait,
        });
        using var producerCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        // The producer owns the session locks: if a step ignores cancellation and
        // the enumerator gives up after StreamShutdownGrace, the session stays
        // locked until that producer actually finishes instead of racing a new turn.
        var producer = ProduceAsync(
            sid, message, ownerId, channel.Writer, lease, distributed, producerCts.Token, request);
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
            if (!producer.IsCompleted)
            {
                producerCts.Cancel();
            }
            try
            {
                await producer.WaitAsync(_options.StreamShutdownGrace).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Client cancelled or stopped enumerating; producer unwound and completed the channel.
            }
            catch (TimeoutException)
            {
                // A step ignored cancellation; detach rather than hanging the enumerator abort.
                // The producer still owns and releases the session locks when it finishes.
                _ = producer.ContinueWith(
                    static task => _ = task.Exception,
                    CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);
            }
        }
    }

    private async Task ProduceAsync(
        string sessionId,
        string message,
        string? ownerId,
        ChannelWriter<ChatEvent> writer,
        IDisposable lease,
        IAsyncDisposable distributed,
        CancellationToken cancellationToken,
        IReadOnlyDictionary<string, object?>? request)
    {
        try
        {
            var progress = new ChatProgressSink(sessionId, writer, _turns);
            var result = await _turns.ExecuteAsync(sessionId, message, ownerId, progress, cancellationToken, request)
                .ConfigureAwait(false);
            await writer.WriteAsync(new ChatEvent
            {
                Kind = ChatEventKind.Message,
                SessionId = sessionId,
                Message = result.Reply,
                Result = result,
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        finally
        {
            writer.TryComplete();
            try
            {
                await distributed.DisposeAsync().ConfigureAwait(false);
            }
            finally
            {
                lease.Dispose();
            }
        }
    }

    /// <summary>Runs one turn and returns its terminal result.</summary>
    public Task<ChatTurnResult> InvokeAsync(
        string message,
        string? sessionId = null,
        CancellationToken cancellationToken = default,
        IReadOnlyDictionary<string, object?>? request = null) =>
        InvokeAsync(message, sessionId, ownerId: null, cancellationToken, request);

    /// <summary>Runs one owner-scoped turn and returns its terminal result.</summary>
    public async Task<ChatTurnResult> InvokeAsync(
        string message,
        string? sessionId,
        string? ownerId,
        CancellationToken cancellationToken = default,
        IReadOnlyDictionary<string, object?>? request = null)
    {
        ChatTurnResult? result = null;
        await foreach (var item in StreamAsync(message, sessionId, ownerId, cancellationToken, request).ConfigureAwait(false))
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
        using var lease = await _locks.AcquireAsync(sessionId, cancellationToken).ConfigureAwait(false);
        await using var distributed = await AcquireDistributedAsync(sessionId, cancellationToken).ConfigureAwait(false);
        await CheckAccessAsync(sessionId, ownerId, cancellationToken).ConfigureAwait(false);
        var context = (await ChatSessionStoreAccess.LoadAsync(_options.Store, sessionId, cancellationToken)
            .ConfigureAwait(false)).Context;
        if (context is null)
        {
            return ChatHistoryProjector.Empty(sessionId);
        }
        return _options.HistoryFactory?.Invoke(context)
               ?? ChatHistoryProjector.Default(_application, sessionId, context);
    }

    /// <summary>Deletes a persisted session; returns true when it existed.</summary>
    public Task<bool> DeleteSessionAsync(string sessionId, CancellationToken cancellationToken = default) =>
        DeleteSessionAsync(sessionId, ownerId: null, cancellationToken);

    /// <summary>Deletes an owner-scoped session; denied sessions throw <see cref="SessionAccessDeniedException"/>.</summary>
    public async Task<bool> DeleteSessionAsync(string sessionId, string? ownerId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        using var lease = await _locks.AcquireAsync(sessionId, cancellationToken).ConfigureAwait(false);
        await using var distributed = await AcquireDistributedAsync(sessionId, cancellationToken).ConfigureAwait(false);
        await CheckAccessAsync(sessionId, ownerId, cancellationToken).ConfigureAwait(false);
        var deleted = _options.Store is IAsyncSessionStore asyncStore
            ? await asyncStore.DeleteAsync(sessionId, cancellationToken).ConfigureAwait(false)
            : await Task.Run(() => _options.Store.Delete(sessionId), cancellationToken).ConfigureAwait(false);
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

    /// <summary>Synchronously runs one turn; blocks the caller on <see cref="InvokeAsync(string, string?, CancellationToken, IReadOnlyDictionary{string, object?}?)"/>.</summary>
    public ChatTurnResult Invoke(string message, string? sessionId = null) =>
        InvokeAsync(message, sessionId).GetAwaiter().GetResult();

    /// <summary>Synchronously runs one owner-scoped turn; blocks the caller on the async implementation.</summary>
    public ChatTurnResult Invoke(string message, string? sessionId, string? ownerId) =>
        InvokeAsync(message, sessionId, ownerId).GetAwaiter().GetResult();

    /// <summary>Synchronously reads persisted session history; blocks the caller on <see cref="HistoryAsync(string, CancellationToken)"/>.</summary>
    public object? History(string sessionId) =>
        HistoryAsync(sessionId).GetAwaiter().GetResult();

    /// <summary>Synchronously reads owner-scoped session history; blocks the caller on the async implementation.</summary>
    public object? History(string sessionId, string? ownerId) =>
        HistoryAsync(sessionId, ownerId).GetAwaiter().GetResult();

    /// <summary>Deletes a persisted session synchronously; prefer <see cref="DeleteSessionAsync(string, CancellationToken)"/> in async code.</summary>
    public bool DeleteSession(string sessionId) =>
        DeleteSessionAsync(sessionId).GetAwaiter().GetResult();

    /// <summary>Deletes an owner-scoped session synchronously; prefer the async overload in async code.</summary>
    public bool DeleteSession(string sessionId, string? ownerId) =>
        DeleteSessionAsync(sessionId, ownerId).GetAwaiter().GetResult();

    private async ValueTask<IAsyncDisposable> AcquireDistributedAsync(
        string sessionId, CancellationToken cancellationToken)
    {
        if (LockProvider is not { } provider)
        {
            return NoopAsyncDisposable.Instance;
        }
        return await provider.AcquireLockAsync(sessionId, cancellationToken).ConfigureAwait(false);
    }

    private sealed class NoopAsyncDisposable : IAsyncDisposable
    {
        public static readonly NoopAsyncDisposable Instance = new();

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
