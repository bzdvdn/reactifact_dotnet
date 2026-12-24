using System.Text.Json;
using Npgsql;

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
public sealed class PostgresSessionStore : IAsyncConcurrentSessionStore, ISessionOwnerStore, ISessionLockProvider
{
    private const string Table = "reactifact_sessions";
    private const string LogTable = "reactifact_session_log";
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly string _connectionString;
    private readonly string? _schema;
    private readonly int? _compactEvery;
    private bool _schemaReady;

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
        _connectionString = connectionString;
        _schema = PostgresSchema.Validate(schema);
        _compactEvery = compactEvery;
    }

    /// <summary>Configured PostgreSQL schema, or null for unqualified tables.</summary>
    public string? Schema => _schema;

    /// <summary>Configured automatic compaction threshold, or null when disabled.</summary>
    public int? CompactEvery => _compactEvery;

    /// <inheritdoc />
    public void Save(string sessionId, Context context) =>
        SaveAsync(sessionId, context).AsTask().GetAwaiter().GetResult();

    /// <inheritdoc />
    public async ValueTask SaveAsync(string sessionId, Context context,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        ArgumentNullException.ThrowIfNull(context);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            EnsureSchema();
            await using var connection = new NpgsqlConnection(_connectionString);
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            using var transaction = connection.BeginTransaction();
            await AcquireSessionLockAsync(connection, transaction, sessionId, cancellationToken)
                .ConfigureAwait(false);
            var (baseJson, baseRevision) = await LoadBaseInfoAsync(connection, transaction, sessionId,
                cancellationToken).ConfigureAwait(false);
            await SaveCoreAsync(connection, transaction, sessionId, context, baseJson, baseRevision,
                cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public Context? Load(string sessionId) => LoadVersioned(sessionId, out _);

    /// <inheritdoc />
    public Context? LoadVersioned(string sessionId, out long revision)
    {
        var (context, loadedRevision) = LoadVersionedAsync(sessionId).AsTask().GetAwaiter().GetResult();
        revision = loadedRevision;
        return context;
    }

    /// <inheritdoc />
    public async ValueTask<Context?> LoadAsync(string sessionId,
        CancellationToken cancellationToken = default) =>
        (await LoadVersionedAsync(sessionId, cancellationToken).ConfigureAwait(false)).Context;

    /// <inheritdoc />
    public async ValueTask<(Context? Context, long Revision)> LoadVersionedAsync(
        string sessionId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            EnsureSchema();
            await using var connection = new NpgsqlConnection(_connectionString);
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            using var transaction = connection.BeginTransaction();
            var (baseJson, baseRevision) = await LoadBaseInfoAsync(connection, transaction, sessionId,
                cancellationToken).ConfigureAwait(false);
            if (baseJson is null)
            {
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                return (null, 0);
            }
            var deltas = new List<SessionDelta>();
            using (var command = connection.CreateCommand())
            {
                command.Transaction = transaction;
                command.CommandText = $"""
                    SELECT entry::text FROM {LogTableName()}
                    WHERE session_id = @id ORDER BY seq;
                    """;
                command.Parameters.AddWithValue("id", sessionId);
                using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    var delta = JsonSerializer.Deserialize<SessionDelta>(reader.GetString(0), JsonDefaults.Options);
                    if (delta is not null)
                    {
                        deltas.Add(delta);
                    }
                }
            }
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            var snapshot = deltas.Count == 0
                ? ContextSerializer.FromJson(baseJson)
                : ContextSerializer.FromJson(JsonSerializer.Serialize(Merge(baseJson, deltas), JsonDefaults.Options));
            return (snapshot, baseRevision);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public bool TrySave(string sessionId, Context context, long? expectedRevision, out long revision)
    {
        var (saved, savedRevision) = TrySaveAsync(sessionId, context, expectedRevision)
            .AsTask().GetAwaiter().GetResult();
        revision = savedRevision;
        return saved;
    }

    /// <inheritdoc />
    public async ValueTask<(bool Saved, long Revision)> TrySaveAsync(
        string sessionId,
        Context context,
        long? expectedRevision,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        ArgumentNullException.ThrowIfNull(context);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            EnsureSchema();
            await using var connection = new NpgsqlConnection(_connectionString);
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            using var transaction = connection.BeginTransaction();
            await AcquireSessionLockAsync(connection, transaction, sessionId, cancellationToken)
                .ConfigureAwait(false);
            var (baseJson, baseRevision) = await LoadBaseInfoAsync(connection, transaction, sessionId,
                cancellationToken).ConfigureAwait(false);
            if (expectedRevision is null)
            {
                if (baseJson is not null)
                {
                    await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                    return (false, 0);
                }
                var created = await SaveCoreAsync(connection, transaction, sessionId, context, null, 0,
                    cancellationToken).ConfigureAwait(false);
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                return (true, created);
            }
            if (baseJson is null || baseRevision != expectedRevision.Value)
            {
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                return (false, 0);
            }
            var savedRevision = await SaveCoreAsync(connection, transaction, sessionId, context, baseJson,
                baseRevision, cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return (true, savedRevision);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public bool Delete(string sessionId) =>
        DeleteAsync(sessionId).AsTask().GetAwaiter().GetResult();

    /// <inheritdoc />
    public async ValueTask<bool> DeleteAsync(string sessionId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            EnsureSchema();
            await using var connection = new NpgsqlConnection(_connectionString);
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            using var transaction = connection.BeginTransaction();
            await AcquireSessionLockAsync(connection, transaction, sessionId, cancellationToken)
                .ConfigureAwait(false);
            using (var log = connection.CreateCommand())
            {
                log.Transaction = transaction;
                log.CommandText = $"DELETE FROM {LogTableName()} WHERE session_id = @id;";
                log.Parameters.AddWithValue("id", sessionId);
                await log.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = $"DELETE FROM {TableName()} WHERE session_id = @id;";
            command.Parameters.AddWithValue("id", sessionId);
            var removed = await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) > 0;
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return removed;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<string> List() => ListAsync().AsTask().GetAwaiter().GetResult();

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<string>> ListAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            EnsureSchema();
            await using var connection = new NpgsqlConnection(_connectionString);
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            using var command = connection.CreateCommand();
            command.CommandText = $"SELECT session_id FROM {TableName()} ORDER BY session_id;";
            using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            var ids = new List<string>();
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                ids.Add(reader.GetString(0));
            }
            return ids;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public async ValueTask<IAsyncDisposable> AcquireLockAsync(string sessionId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        var key = "chat:" + sessionId;
        var connection = new NpgsqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT pg_advisory_lock(hashtextextended(@key::text, 0));";
            command.Parameters.AddWithValue("key", key);
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            return new PostgresTurnLock(connection, key);
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private sealed class PostgresTurnLock(NpgsqlConnection connection, string key) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            try
            {
                using var command = connection.CreateCommand();
                command.CommandText = "SELECT pg_advisory_unlock(hashtextextended(@key::text, 0));";
                command.Parameters.AddWithValue("key", key);
                await command.ExecuteNonQueryAsync().ConfigureAwait(false);
            }
            finally
            {
                await connection.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    /// <inheritdoc />
    public async ValueTask<string?> GetOwnerAsync(string sessionId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            EnsureSchema();
            await using var connection = new NpgsqlConnection(_connectionString);
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            using var command = connection.CreateCommand();
            command.CommandText = $"SELECT owner_id FROM {TableName()} WHERE session_id = @id;";
            command.Parameters.AddWithValue("id", sessionId);
            var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
            return value is string owner && owner.Length > 0 ? owner : null;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public async ValueTask<bool> TryClaimOwnerAsync(string sessionId, string ownerId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerId);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            EnsureSchema();
            await using var connection = new NpgsqlConnection(_connectionString);
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                UPDATE {TableName()}
                SET owner_id = @owner
                WHERE session_id = @id AND (owner_id IS NULL OR owner_id = @owner);
                """;
            command.Parameters.AddWithValue("owner", ownerId);
            command.Parameters.AddWithValue("id", sessionId);
            return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) > 0;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public async ValueTask RemoveOwnerAsync(string sessionId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            EnsureSchema();
            await using var connection = new NpgsqlConnection(_connectionString);
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            using var command = connection.CreateCommand();
            command.CommandText = $"UPDATE {TableName()} SET owner_id = NULL WHERE session_id = @id;";
            command.Parameters.AddWithValue("id", sessionId);
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static ContextSnapshot Merge(string baseJson, IReadOnlyList<SessionDelta> deltas)
    {
        var baseSnapshot = JsonSerializer.Deserialize<ContextSnapshot>(baseJson, JsonDefaults.Options)
                           ?? throw new InvalidOperationException("stored session snapshot JSON is null");
        var artifacts = baseSnapshot.Artifacts.ToList();
        var deleted = baseSnapshot.Deleted.ToList();
        var versions = baseSnapshot.Versions.ToList();
        var commits = baseSnapshot.Commits.ToList();
        var relations = baseSnapshot.Relations;
        var events = baseSnapshot.Events;
        var version = baseSnapshot.Version;
        foreach (var delta in deltas)
        {
            foreach (var artifact in delta.Artifacts)
            {
                var index = artifacts.FindIndex(existing => existing.Id == artifact.Id);
                if (index >= 0)
                {
                    artifacts[index] = artifact;
                }
                else
                {
                    artifacts.Add(artifact);
                }
            }
            foreach (var artifact in delta.Deleted)
            {
                var index = deleted.FindIndex(existing => existing.Id == artifact.Id);
                if (index >= 0)
                {
                    deleted[index] = artifact;
                }
                else
                {
                    deleted.Add(artifact);
                }
            }
            foreach (var record in delta.Versions)
            {
                var index = versions.FindIndex(existing =>
                    existing.ArtifactId == record.ArtifactId && existing.Version == record.Version);
                if (index >= 0)
                {
                    versions[index] = record;
                }
                else
                {
                    versions.Add(record);
                }
            }
            foreach (var commit in delta.Commits)
            {
                if (!commits.Any(existing => existing.Id == commit.Id))
                {
                    commits.Add(commit);
                }
            }
            relations = delta.Relations;
            events = delta.Events;
            version = delta.Version;
        }
        return new ContextSnapshot
        {
            Version = version,
            Artifacts = artifacts,
            Deleted = deleted,
            Versions = versions,
            Relations = relations,
            Events = events,
            Commits = commits,
        };
    }

    private async ValueTask<(string? Json, long Revision)> LoadBaseInfoAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string sessionId,
        CancellationToken cancellationToken)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"SELECT json::text, revision FROM {TableName()} WHERE session_id = @id;";
        command.Parameters.AddWithValue("id", sessionId);
        using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? (reader.GetString(0), reader.GetInt64(1))
            : (null, 0);
    }

    private static async ValueTask AcquireSessionLockAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string sessionId,
        CancellationToken cancellationToken)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT pg_advisory_xact_lock(hashtextextended('store:' || @id::text, 0));";
        command.Parameters.AddWithValue("id", sessionId);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private async ValueTask<long> SaveCoreAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string sessionId,
        Context context,
        string? baseJson,
        long baseRevision,
        CancellationToken cancellationToken)
    {
        var baseSnapshot = baseJson is null
            ? null
            : JsonSerializer.Deserialize<ContextSnapshot>(baseJson, JsonDefaults.Options);
        var entryCount = baseSnapshot is null
            ? 0
            : await CountLogAsync(connection, transaction, sessionId, cancellationToken).ConfigureAwait(false);
        var needsSnapshot = baseSnapshot is null ||
                            context.Version < baseSnapshot.Version ||
                            (_compactEvery is { } every && entryCount + 1 >= every);
        var nextRevision = baseRevision + 1;
        if (needsSnapshot)
        {
            using var upsert = connection.CreateCommand();
            upsert.Transaction = transaction;
            upsert.CommandText = baseSnapshot is null
                ? $"""
                    INSERT INTO {TableName()} (session_id, json, updated_at, revision)
                    VALUES (@id, @json::jsonb, @at, @rev);
                    """
                : $"""
                    UPDATE {TableName()}
                    SET json = @json::jsonb, updated_at = @at, revision = @rev
                    WHERE session_id = @id;
                    """;
            upsert.Parameters.AddWithValue("id", sessionId);
            upsert.Parameters.AddWithValue("json", ContextSerializer.ToJson(context));
            upsert.Parameters.AddWithValue("at", DateTimeOffset.UtcNow);
            upsert.Parameters.AddWithValue("rev", nextRevision);
            await upsert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            using var clear = connection.CreateCommand();
            clear.Transaction = transaction;
            clear.CommandText = $"DELETE FROM {LogTableName()} WHERE session_id = @id;";
            clear.Parameters.AddWithValue("id", sessionId);
            await clear.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        else
        {
            var current = ContextSerializer.ToSnapshot(context);
            var delta = SessionDelta.FromSnapshots(baseSnapshot!, current);
            using var append = connection.CreateCommand();
            append.Transaction = transaction;
            append.CommandText = $"""
                INSERT INTO {LogTableName()} (session_id, entry)
                VALUES (@id, @entry::jsonb);
                """;
            append.Parameters.AddWithValue("id", sessionId);
            append.Parameters.AddWithValue("entry", JsonSerializer.Serialize(delta, JsonDefaults.Options));
            await append.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            using var touch = connection.CreateCommand();
            touch.Transaction = transaction;
            touch.CommandText = $"""
                UPDATE {TableName()} SET updated_at = @at, revision = @rev WHERE session_id = @id;
                """;
            touch.Parameters.AddWithValue("at", DateTimeOffset.UtcNow);
            touch.Parameters.AddWithValue("rev", nextRevision);
            touch.Parameters.AddWithValue("id", sessionId);
            await touch.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        return nextRevision;
    }

    private async ValueTask<int> CountLogAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string sessionId,
        CancellationToken cancellationToken)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"SELECT COUNT(*) FROM {LogTableName()} WHERE session_id = @id;";
        command.Parameters.AddWithValue("id", sessionId);
        var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return Convert.ToInt32(value);
    }

    private NpgsqlConnection Open()
    {
        var connection = new NpgsqlConnection(_connectionString);
        connection.Open();
        return connection;
    }

    private string TableName() => PostgresSchema.Qualified(_schema, Table);

    private string LogTableName() => PostgresSchema.Qualified(_schema, LogTable);

    private void EnsureSchema()
    {
        if (_schemaReady)
        {
            return;
        }
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        PostgresSchema.Ensure(connection, transaction, _schema,
            [Table, LogTable], [Table, LogTable]);
        using (var sessions = connection.CreateCommand())
        {
            sessions.Transaction = transaction;
            sessions.CommandText = $"""
                CREATE TABLE IF NOT EXISTS {TableName()} (
                    session_id TEXT PRIMARY KEY NOT NULL,
                    json JSONB NOT NULL,
                    updated_at TIMESTAMPTZ NOT NULL,
                    revision BIGINT NOT NULL DEFAULT 0,
                    owner_id TEXT NULL
                );
                ALTER TABLE {TableName()}
                    ADD COLUMN IF NOT EXISTS revision BIGINT NOT NULL DEFAULT 0;
                ALTER TABLE {TableName()}
                    ADD COLUMN IF NOT EXISTS owner_id TEXT NULL;
                """;
            sessions.ExecuteNonQuery();
        }
        using (var log = connection.CreateCommand())
        {
            log.Transaction = transaction;
            log.CommandText = $"""
                CREATE TABLE IF NOT EXISTS {LogTableName()} (
                    seq BIGSERIAL PRIMARY KEY,
                    session_id TEXT NOT NULL REFERENCES {TableName()}(session_id) ON DELETE CASCADE,
                    entry JSONB NOT NULL
                );
                CREATE INDEX IF NOT EXISTS idx_session_log_session
                    ON {LogTableName()}(session_id, seq);
                """;
            log.ExecuteNonQuery();
        }
        transaction.Commit();
        _schemaReady = true;
    }

    private sealed record SessionDelta
    {
        public int Version { get; init; }
        public IReadOnlyList<ArtifactSnapshot> Artifacts { get; init; } = [];
        public IReadOnlyList<ArtifactSnapshot> Deleted { get; init; } = [];
        public IReadOnlyList<ArtifactVersionSnapshot> Versions { get; init; } = [];
        public IReadOnlyList<Relation> Relations { get; init; } = [];
        public IReadOnlyList<EventSnapshot> Events { get; init; } = [];
        public IReadOnlyList<Commit> Commits { get; init; } = [];

        public static SessionDelta FromSnapshots(ContextSnapshot previous, ContextSnapshot current)
        {
            var artifactKeys = previous.Artifacts.ToDictionary(
                artifact => artifact.Id,
                artifact => (artifact.Version, artifact.ContentHash), StringComparer.Ordinal);
            var artifacts = current.Artifacts.Where(artifact =>
                !artifactKeys.TryGetValue(artifact.Id, out var old) ||
                old.Version != artifact.Version ||
                !string.Equals(old.ContentHash, artifact.ContentHash, StringComparison.Ordinal)).ToArray();
            var deletedKeys = previous.Deleted.ToDictionary(
                artifact => artifact.Id,
                artifact => (artifact.Version, artifact.ContentHash), StringComparer.Ordinal);
            var deleted = current.Deleted.Where(artifact =>
                !deletedKeys.TryGetValue(artifact.Id, out var old) ||
                old.Version != artifact.Version ||
                !string.Equals(old.ContentHash, artifact.ContentHash, StringComparison.Ordinal)).ToArray();
            var versionKeys = previous.Versions
                .Select(record => (record.ArtifactId, record.Version))
                .ToHashSet();
            var versions = current.Versions
                .Where(record => !versionKeys.Contains((record.ArtifactId, record.Version)))
                .ToArray();
            var commitIds = previous.Commits.Select(commit => commit.Id).ToHashSet(StringComparer.Ordinal);
            var commits = current.Commits.Where(commit => !commitIds.Contains(commit.Id)).ToArray();
            return new SessionDelta
            {
                Version = current.Version,
                Artifacts = artifacts,
                Deleted = deleted,
                Versions = versions,
                Relations = current.Relations,
                Events = current.Events,
                Commits = commits,
            };
        }
    }
}
