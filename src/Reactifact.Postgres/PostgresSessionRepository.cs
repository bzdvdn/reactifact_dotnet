using System.Text.Json;
using Npgsql;

namespace Reactifact.Postgres;

/// <summary>
/// PostgreSQL access layer for <see cref="PostgresSessionStore"/>.
/// All operations use short transactions and PostgreSQL advisory locks; there
/// is no process-wide gate serializing unrelated sessions.
/// </summary>
internal sealed class PostgresSessionRepository
{
    private readonly string _connectionString;
    private readonly string? _schema;
    private readonly int? _compactEvery;
    private readonly SemaphoreSlim _schemaGate = new(1, 1);
    private volatile bool _schemaReady;

    public PostgresSessionRepository(string connectionString, string? schema, int? compactEvery)
    {
        _connectionString = connectionString;
        _schema = schema;
        _compactEvery = compactEvery;
    }

    public async ValueTask SaveAsync(string sessionId, Context context,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        ArgumentNullException.ThrowIfNull(context);
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        using var transaction = connection.BeginTransaction();
        await AcquireSessionLockAsync(connection, transaction, sessionId, cancellationToken).ConfigureAwait(false);
        var (baseJson, baseRevision) = await LoadBaseInfoAsync(connection, transaction, sessionId,
            cancellationToken).ConfigureAwait(false);
        await SaveCoreAsync(connection, transaction, sessionId, context, baseJson, baseRevision,
            cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<(Context? Context, long Revision)> LoadVersionedAsync(
        string sessionId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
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
                SELECT entry::text FROM {PostgresSessionSchema.LogTableName(_schema)}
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
            : ContextSerializer.FromJson(JsonSerializer.Serialize(
                SessionDeltaMerger.Merge(baseJson, deltas), JsonDefaults.Options));
        return (snapshot, baseRevision);
    }

    public async ValueTask<(bool Saved, long Revision)> TrySaveAsync(
        string sessionId,
        Context context,
        long? expectedRevision,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        ArgumentNullException.ThrowIfNull(context);
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        using var transaction = connection.BeginTransaction();
        await AcquireSessionLockAsync(connection, transaction, sessionId, cancellationToken).ConfigureAwait(false);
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

    public async ValueTask<bool> DeleteAsync(string sessionId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        using var transaction = connection.BeginTransaction();
        await AcquireSessionLockAsync(connection, transaction, sessionId, cancellationToken).ConfigureAwait(false);
        using (var log = connection.CreateCommand())
        {
            log.Transaction = transaction;
            log.CommandText = $"DELETE FROM {PostgresSessionSchema.LogTableName(_schema)} WHERE session_id = @id;";
            log.Parameters.AddWithValue("id", sessionId);
            await log.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"DELETE FROM {PostgresSessionSchema.TableName(_schema)} WHERE session_id = @id;";
        command.Parameters.AddWithValue("id", sessionId);
        var removed = await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) > 0;
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return removed;
    }

    public async ValueTask<IReadOnlyList<string>> ListAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT session_id FROM {PostgresSessionSchema.TableName(_schema)} ORDER BY session_id;";
        using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var ids = new List<string>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            ids.Add(reader.GetString(0));
        }
        return ids;
    }

    public async ValueTask<IAsyncDisposable> AcquireTurnLockAsync(string sessionId,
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

    public async ValueTask<string?> GetOwnerAsync(string sessionId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT owner_id FROM {PostgresSessionSchema.TableName(_schema)} WHERE session_id = @id;";
        command.Parameters.AddWithValue("id", sessionId);
        var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return value is string owner && owner.Length > 0 ? owner : null;
    }

    public async ValueTask<bool> TryClaimOwnerAsync(string sessionId, string ownerId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerId);
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        using var command = connection.CreateCommand();
        command.CommandText = $"""
            UPDATE {PostgresSessionSchema.TableName(_schema)}
            SET owner_id = @owner
            WHERE session_id = @id AND (owner_id IS NULL OR owner_id = @owner);
            """;
        command.Parameters.AddWithValue("owner", ownerId);
        command.Parameters.AddWithValue("id", sessionId);
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) > 0;
    }

    public async ValueTask RemoveOwnerAsync(string sessionId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        using var command = connection.CreateCommand();
        command.CommandText = $"UPDATE {PostgresSessionSchema.TableName(_schema)} SET owner_id = NULL WHERE session_id = @id;";
        command.Parameters.AddWithValue("id", sessionId);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private async ValueTask<NpgsqlConnection> OpenConnectionAsync(CancellationToken cancellationToken)
    {
        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
        var connection = new NpgsqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        return connection;
    }

    private async ValueTask EnsureSchemaAsync(CancellationToken cancellationToken)
    {
        if (_schemaReady)
        {
            return;
        }
        await _schemaGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_schemaReady)
            {
                return;
            }
            await using var connection = new NpgsqlConnection(_connectionString);
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            using var transaction = connection.BeginTransaction();
            await PostgresSessionSchema.EnsureAsync(connection, transaction, _schema, cancellationToken)
                .ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            _schemaReady = true;
        }
        finally
        {
            _schemaGate.Release();
        }
    }

    private async ValueTask<(string? Json, long Revision)> LoadBaseInfoAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string sessionId,
        CancellationToken cancellationToken)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
            $"SELECT json::text, revision FROM {PostgresSessionSchema.TableName(_schema)} WHERE session_id = @id;";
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
        var current = ContextSerializer.ToSnapshot(context);
        var entryCount = baseSnapshot is null
            ? 0
            : await CountLogAsync(connection, transaction, sessionId, cancellationToken).ConfigureAwait(false);
        var needsSnapshot = baseSnapshot is null ||
                            context.Version < baseSnapshot.Version ||
                            current.BaseVersion != baseSnapshot.BaseVersion ||
                            (_compactEvery is { } every && entryCount + 1 >= every);
        var nextRevision = baseRevision + 1;
        if (needsSnapshot)
        {
            using var upsert = connection.CreateCommand();
            upsert.Transaction = transaction;
            upsert.CommandText = baseSnapshot is null
                ? $"""
                    INSERT INTO {PostgresSessionSchema.TableName(_schema)} (session_id, json, updated_at, revision)
                    VALUES (@id, @json::jsonb, @at, @rev);
                    """
                : $"""
                    UPDATE {PostgresSessionSchema.TableName(_schema)}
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
            clear.CommandText = $"DELETE FROM {PostgresSessionSchema.LogTableName(_schema)} WHERE session_id = @id;";
            clear.Parameters.AddWithValue("id", sessionId);
            await clear.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        else
        {
            var delta = SessionDelta.FromSnapshots(baseSnapshot!, current);
            using var append = connection.CreateCommand();
            append.Transaction = transaction;
            append.CommandText = $"""
                INSERT INTO {PostgresSessionSchema.LogTableName(_schema)} (session_id, entry)
                VALUES (@id, @entry::jsonb);
                """;
            append.Parameters.AddWithValue("id", sessionId);
            append.Parameters.AddWithValue("entry", JsonSerializer.Serialize(delta, JsonDefaults.Options));
            await append.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            using var touch = connection.CreateCommand();
            touch.Transaction = transaction;
            touch.CommandText = $"""
                UPDATE {PostgresSessionSchema.TableName(_schema)}
                SET updated_at = @at, revision = @rev
                WHERE session_id = @id;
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
        command.CommandText =
            $"SELECT COUNT(*) FROM {PostgresSessionSchema.LogTableName(_schema)} WHERE session_id = @id;";
        command.Parameters.AddWithValue("id", sessionId);
        var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return Convert.ToInt32(value);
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
}
