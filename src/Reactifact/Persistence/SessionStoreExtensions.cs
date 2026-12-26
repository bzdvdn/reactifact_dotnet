namespace Reactifact;

/// <summary>History, checkpoint and fork helpers shared by all <see cref="ISessionStore"/> implementations.</summary>
public static class SessionStoreExtensions
{
    /// <summary>Returns a session's commit history as lightweight checkpoints, oldest first.</summary>
    /// <exception cref="KeyNotFoundException">The session does not exist.</exception>
    public static async ValueTask<IReadOnlyList<ContextCheckpoint>> CheckpointsAsync(
        this ISessionStore store,
        string sessionId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        var context = await LoadForAsync(store, sessionId, cancellationToken).ConfigureAwait(false)
                      ?? throw new KeyNotFoundException($"session '{sessionId}' not found");
        return context.Checkpoints();
    }

    /// <summary>Loads a session at an earlier context version asynchronously.</summary>
    public static async ValueTask<Context?> LoadAtAsync(
        this ISessionStore store,
        string sessionId,
        int version,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(store);
        var context = await LoadForAsync(store, sessionId, cancellationToken).ConfigureAwait(false);
        return context?.At(version);
    }

    /// <summary>Loads a session at a commit checkpoint asynchronously.</summary>
    public static async ValueTask<Context?> LoadAtAsync(
        this ISessionStore store,
        string sessionId,
        ContextCheckpoint checkpoint,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(checkpoint);
        var context = await LoadForAsync(store, sessionId, cancellationToken).ConfigureAwait(false);
        return context?.At(checkpoint);
    }

    /// <summary>
    /// Asynchronously creates a new session from an existing one, optionally at
    /// a checkpoint (time-travel/fork). The source session is never mutated.
    /// </summary>
    /// <exception cref="KeyNotFoundException">The source session does not exist.</exception>
    /// <exception cref="InvalidOperationException">The destination exists and <paramref name="overwrite"/> is false.</exception>
    public static async ValueTask<Context> ForkAsync(
        this ISessionStore store,
        string sessionId,
        string newSessionId,
        int? atVersion = null,
        ContextCheckpoint? atCheckpoint = null,
        bool overwrite = false,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        ArgumentException.ThrowIfNullOrWhiteSpace(newSessionId);
        if (!overwrite && await LoadForAsync(store, newSessionId, cancellationToken).ConfigureAwait(false) is not null)
        {
            throw new InvalidOperationException($"session '{newSessionId}' already exists");
        }
        var source = await LoadForAsync(store, sessionId, cancellationToken).ConfigureAwait(false)
                     ?? throw new KeyNotFoundException($"session '{sessionId}' not found");
        Context forked;
        if (atCheckpoint is not null)
        {
            forked = source.At(atCheckpoint);
        }
        else if (atVersion is { } version)
        {
            forked = source.At(version);
        }
        else
        {
            forked = source.Branch();
        }
        if (store is IAsyncSessionStore asyncStore)
        {
            await asyncStore.SaveAsync(newSessionId, forked, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await Task.Run(() => store.Save(newSessionId, forked), cancellationToken).ConfigureAwait(false);
        }
        return forked;
    }

    private static async ValueTask<Context?> LoadForAsync(
        ISessionStore store,
        string sessionId,
        CancellationToken cancellationToken)
    {
        return store is IAsyncSessionStore asyncStore
            ? await asyncStore.LoadAsync(sessionId, cancellationToken).ConfigureAwait(false)
            : await Task.Run(() => store.Load(sessionId), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Returns a session's commit history as lightweight checkpoints, oldest first.</summary>
    /// <exception cref="KeyNotFoundException">The session does not exist.</exception>
    public static IReadOnlyList<ContextCheckpoint> Checkpoints(this ISessionStore store, string sessionId)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        var context = store.Load(sessionId)
                      ?? throw new KeyNotFoundException($"session '{sessionId}' not found");
        return context.Checkpoints();
    }

    /// <summary>Loads a session at an earlier context version or commit checkpoint.</summary>
    public static Context? LoadAt(this ISessionStore store, string sessionId, int version)
    {
        ArgumentNullException.ThrowIfNull(store);
        return store.Load(sessionId)?.At(version);
    }

    /// <summary>Loads a session at a commit checkpoint.</summary>
    public static Context? LoadAt(this ISessionStore store, string sessionId, ContextCheckpoint checkpoint)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(checkpoint);
        return store.Load(sessionId)?.At(checkpoint);
    }

    /// <summary>
    /// Creates a new session from an existing one, optionally at a checkpoint
    /// (time-travel/fork). The source session is never mutated.
    /// </summary>
    /// <exception cref="KeyNotFoundException">The source session does not exist.</exception>
    /// <exception cref="InvalidOperationException">The destination exists and <paramref name="overwrite"/> is false.</exception>
    public static Context Fork(
        this ISessionStore store,
        string sessionId,
        string newSessionId,
        int? atVersion = null,
        ContextCheckpoint? atCheckpoint = null,
        bool overwrite = false)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        ArgumentException.ThrowIfNullOrWhiteSpace(newSessionId);
        if (!overwrite && store.Load(newSessionId) is not null)
        {
            throw new InvalidOperationException($"session '{newSessionId}' already exists");
        }
        var source = store.Load(sessionId)
                     ?? throw new KeyNotFoundException($"session '{sessionId}' not found");
        Context forked;
        if (atCheckpoint is not null)
        {
            forked = source.At(atCheckpoint);
        }
        else if (atVersion is { } version)
        {
            forked = source.At(version);
        }
        else
        {
            forked = source.Branch();
        }
        store.Save(newSessionId, forked);
        return forked;
    }
}
