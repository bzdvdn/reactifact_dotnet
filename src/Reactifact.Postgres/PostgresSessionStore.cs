namespace Reactifact.Postgres;

/// <summary>
/// PostgreSQL-backed session store: a JSONB snapshot in
/// <c>reactifact_sessions</c> plus an append-only commit log in
/// <c>reactifact_session_log</c>. After the first save subsequent saves append
/// only changed artifacts/versions/commits; the snapshot is compacted (rewritten
/// atomically with clearing the log) after <c>compactEvery</c> appends, on
/// rollback, or when compaction is disabled explicitly with <c>null</c>.
/// Tables live in the <c>reactifact</c> schema by default; pass
/// <c>schema: "public"</c> or <c>schema: null</c> for legacy/search_path tables.
/// </summary>
/// <remarks>
/// Async operations open short transactions and rely on PostgreSQL per-session
/// advisory locks and compare-and-set revisions; there is no process-wide gate
/// serializing unrelated sessions. Synchronous <c>ISessionStore</c> members live
/// in <c>PostgresSessionStore.Sync.cs</c> and block on the async implementation;
/// prefer the async API in ASP.NET Core and other async hosts.
/// </remarks>
public sealed partial class PostgresSessionStore : IAsyncConcurrentSessionStore, ISessionOwnerStore, ISessionLockProvider
{
    private readonly PostgresSessionRepository _repository;
    private readonly string? _schema;
    private readonly int? _compactEvery;

    /// <summary>Creates a PostgreSQL session store.</summary>
    /// <param name="connectionString">Npgsql connection string.</param>
    /// <param name="schema">Schema name (default <c>reactifact</c>); null keeps unqualified search_path tables.</param>
    /// <param name="compactEvery">Append entries before snapshot compaction (default 100); null disables automatic compaction.</param>
    public PostgresSessionStore(
        string connectionString,
        string? schema = PostgresSchema.DefaultSchema,
        int? compactEvery = 100)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        if (compactEvery is < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(compactEvery), "compactEvery must be positive or null");
        }
        _schema = PostgresSchema.Validate(schema);
        _compactEvery = compactEvery;
        _repository = new PostgresSessionRepository(connectionString, _schema, compactEvery);
    }

    /// <summary>Configured PostgreSQL schema, or null for unqualified tables.</summary>
    public string? Schema => _schema;

    /// <summary>Configured automatic compaction threshold, or null when disabled.</summary>
    public int? CompactEvery => _compactEvery;

    /// <inheritdoc />
    public ValueTask SaveAsync(string sessionId, Context context,
        CancellationToken cancellationToken = default) =>
        _repository.SaveAsync(sessionId, context, cancellationToken);

    /// <inheritdoc />
    public async ValueTask<Context?> LoadAsync(string sessionId, CancellationToken cancellationToken = default) =>
        (await LoadVersionedAsync(sessionId, cancellationToken).ConfigureAwait(false)).Context;

    /// <inheritdoc />
    public ValueTask<(Context? Context, long Revision)> LoadVersionedAsync(
        string sessionId, CancellationToken cancellationToken = default) =>
        _repository.LoadVersionedAsync(sessionId, cancellationToken);

    /// <inheritdoc />
    public ValueTask<(bool Saved, long Revision)> TrySaveAsync(
        string sessionId,
        Context context,
        long? expectedRevision,
        CancellationToken cancellationToken = default) =>
        _repository.TrySaveAsync(sessionId, context, expectedRevision, cancellationToken);

    /// <inheritdoc />
    public ValueTask<bool> DeleteAsync(string sessionId,
        CancellationToken cancellationToken = default) =>
        _repository.DeleteAsync(sessionId, cancellationToken);

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<string>> ListAsync(CancellationToken cancellationToken = default) =>
        _repository.ListAsync(cancellationToken);

    /// <inheritdoc />
    public ValueTask<IAsyncDisposable> AcquireLockAsync(string sessionId,
        CancellationToken cancellationToken = default) =>
        _repository.AcquireTurnLockAsync(sessionId, cancellationToken);

    /// <inheritdoc />
    public ValueTask<string?> GetOwnerAsync(string sessionId,
        CancellationToken cancellationToken = default) =>
        _repository.GetOwnerAsync(sessionId, cancellationToken);

    /// <inheritdoc />
    public ValueTask<bool> TryClaimOwnerAsync(string sessionId, string ownerId,
        CancellationToken cancellationToken = default) =>
        _repository.TryClaimOwnerAsync(sessionId, ownerId, cancellationToken);

    /// <inheritdoc />
    public ValueTask RemoveOwnerAsync(string sessionId, CancellationToken cancellationToken = default) =>
        _repository.RemoveOwnerAsync(sessionId, cancellationToken);
}
