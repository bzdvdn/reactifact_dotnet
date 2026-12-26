using Microsoft.Data.Sqlite;
using Reactifact.Internal;

namespace Reactifact.Sqlite;

/// <summary>
/// SQLite-backed session store: one row per session holding the serialized
/// <see cref="Context"/> snapshot plus an optimistic revision column.
/// </summary>
public sealed class SqliteSessionStore : IAsyncConcurrentSessionStore, ISessionOwnerStore, ISessionLockProvider
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly string _connectionString;
    private readonly string _lockPath;

    /// <summary>Opens (or creates) a SQLite database file for sessions.</summary>
    /// <param name="databasePath">Path to the SQLite database file.</param>
    public SqliteSessionStore(string databasePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        var fullPath = Path.GetFullPath(databasePath);
        var directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = fullPath,
            Pooling = true,
        }.ToString();
        _lockPath = fullPath + ".turn.lock";
        EnsureSchema();
    }

    /// <inheritdoc />
    public void Save(string sessionId, Context context)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        ArgumentNullException.ThrowIfNull(context);
        var json = ContextSerializer.ToJson(context);
        _gate.Wait();
        try
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO reactifact_sessions (session_id, json, updated_at, revision)
                VALUES ($id, $json, $at, 1)
                ON CONFLICT(session_id) DO UPDATE SET
                    json = excluded.json,
                    updated_at = excluded.updated_at,
                    revision = reactifact_sessions.revision + 1;
                """;
            command.Parameters.AddWithValue("$id", sessionId);
            command.Parameters.AddWithValue("$json", json);
            command.Parameters.AddWithValue("$at", DateTimeOffset.UtcNow.ToString("O"));
            command.ExecuteNonQuery();
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public async ValueTask SaveAsync(string sessionId, Context context,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        ArgumentNullException.ThrowIfNull(context);
        var json = ContextSerializer.ToJson(context);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
            using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO reactifact_sessions (session_id, json, updated_at, revision)
                VALUES ($id, $json, $at, 1)
                ON CONFLICT(session_id) DO UPDATE SET
                    json = excluded.json,
                    updated_at = excluded.updated_at,
                    revision = reactifact_sessions.revision + 1;
                """;
            command.Parameters.AddWithValue("$id", sessionId);
            command.Parameters.AddWithValue("$json", json);
            command.Parameters.AddWithValue("$at", DateTimeOffset.UtcNow.ToString("O"));
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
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
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        _gate.Wait();
        try
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT json, revision FROM reactifact_sessions WHERE session_id = $id;";
            command.Parameters.AddWithValue("$id", sessionId);
            using var reader = command.ExecuteReader();
            if (!reader.Read())
            {
                revision = 0;
                return null;
            }
            revision = reader.GetInt64(1);
            var json = reader.GetString(0);
            return ContextSerializer.FromJson(json);
        }
        finally
        {
            _gate.Release();
        }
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
            using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT json, revision FROM reactifact_sessions WHERE session_id = $id;";
            command.Parameters.AddWithValue("$id", sessionId);
            using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                return (null, 0);
            }
            var revision = reader.GetInt64(1);
            var json = reader.GetString(0);
            return (ContextSerializer.FromJson(json), revision);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public bool TrySave(string sessionId, Context context, long? expectedRevision, out long revision)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        ArgumentNullException.ThrowIfNull(context);
        var json = ContextSerializer.ToJson(context);
        _gate.Wait();
        try
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            if (expectedRevision is null)
            {
                command.CommandText = """
                    INSERT INTO reactifact_sessions (session_id, json, updated_at, revision)
                    VALUES ($id, $json, $at, 1)
                    ON CONFLICT(session_id) DO NOTHING;
                    """;
            }
            else
            {
                command.CommandText = """
                    UPDATE reactifact_sessions
                    SET json = $json, updated_at = $at, revision = revision + 1
                    WHERE session_id = $id AND revision = $expected;
                    """;
                command.Parameters.AddWithValue("$expected", expectedRevision.Value);
            }
            command.Parameters.AddWithValue("$id", sessionId);
            command.Parameters.AddWithValue("$json", json);
            command.Parameters.AddWithValue("$at", DateTimeOffset.UtcNow.ToString("O"));
            var affected = command.ExecuteNonQuery();
            if (affected == 0)
            {
                revision = 0;
                return false;
            }
            revision = (expectedRevision ?? 0) + 1;
            return true;
        }
        finally
        {
            _gate.Release();
        }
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
        var json = ContextSerializer.ToJson(context);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
            using var command = connection.CreateCommand();
            if (expectedRevision is null)
            {
                command.CommandText = """
                    INSERT INTO reactifact_sessions (session_id, json, updated_at, revision)
                    VALUES ($id, $json, $at, 1)
                    ON CONFLICT(session_id) DO NOTHING;
                    """;
            }
            else
            {
                command.CommandText = """
                    UPDATE reactifact_sessions
                    SET json = $json, updated_at = $at, revision = revision + 1
                    WHERE session_id = $id AND revision = $expected;
                    """;
                command.Parameters.AddWithValue("$expected", expectedRevision.Value);
            }
            command.Parameters.AddWithValue("$id", sessionId);
            command.Parameters.AddWithValue("$json", json);
            command.Parameters.AddWithValue("$at", DateTimeOffset.UtcNow.ToString("O"));
            var affected = await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            return affected == 0
                ? (false, 0)
                : (true, (expectedRevision ?? 0) + 1);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public bool Delete(string sessionId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        _gate.Wait();
        try
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = "DELETE FROM reactifact_sessions WHERE session_id = $id;";
            command.Parameters.AddWithValue("$id", sessionId);
            return command.ExecuteNonQuery() > 0;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public async ValueTask<bool> DeleteAsync(string sessionId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
            using var command = connection.CreateCommand();
            command.CommandText = "DELETE FROM reactifact_sessions WHERE session_id = $id;";
            command.Parameters.AddWithValue("$id", sessionId);
            return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) > 0;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<string> List()
    {
        _gate.Wait();
        try
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT session_id FROM reactifact_sessions;";
            using var reader = command.ExecuteReader();
            var ids = new List<string>();
            while (reader.Read())
            {
                ids.Add(reader.GetString(0));
            }
            ids.Sort(StringComparer.Ordinal);
            return ids;
        }
        finally
        {
            _gate.Release();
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
            using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT owner_id FROM reactifact_sessions WHERE session_id = $id;";
            command.Parameters.AddWithValue("$id", sessionId);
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
            using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
            using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE reactifact_sessions
                SET owner_id = $owner
                WHERE session_id = $id AND (owner_id IS NULL OR owner_id = $owner);
                """;
            command.Parameters.AddWithValue("$owner", ownerId);
            command.Parameters.AddWithValue("$id", sessionId);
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
            using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
            using var command = connection.CreateCommand();
            command.CommandText = "UPDATE reactifact_sessions SET owner_id = NULL WHERE session_id = $id;";
            command.Parameters.AddWithValue("$id", sessionId);
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<string>> ListAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT session_id FROM reactifact_sessions;";
            using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            var ids = new List<string>();
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                ids.Add(reader.GetString(0));
            }
            ids.Sort(StringComparer.Ordinal);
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
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (true)
        {
            try
            {
                var stream = new FileStream(_lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                return new TurnLock(stream);
            }
            catch (IOException) when (DateTime.UtcNow < deadline)
            {
                await Task.Delay(10, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private sealed class TurnLock(FileStream stream) : IAsyncDisposable
    {
        public ValueTask DisposeAsync()
        {
            stream.Dispose();
            return ValueTask.CompletedTask;
        }
    }

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        ConfigureConnection(connection);
        return connection;
    }

    private async ValueTask<SqliteConnection> OpenAsync(CancellationToken cancellationToken)
    {
        var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        ConfigureConnection(connection);
        return connection;
    }

    private static void ConfigureConnection(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA busy_timeout = 5000;";
        command.ExecuteNonQuery();
    }

    private const string MigrationComponent = "sessions";

    private static readonly SqliteMigration[] SchemaMigrations =
    [
        new(1, "sessions baseline with legacy revision/owner columns", ApplyBaseline),
    ];

    private static void ApplyBaseline(SqliteConnection connection, SqliteTransaction transaction)
    {
        SqliteSchemaMigrations.Execute(connection, transaction, """
            CREATE TABLE IF NOT EXISTS reactifact_sessions (
                session_id TEXT PRIMARY KEY NOT NULL,
                json TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                revision INTEGER NOT NULL DEFAULT 0,
                owner_id TEXT NULL
            );
            """);
        var existingColumns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var columns = connection.CreateCommand())
        {
            columns.Transaction = transaction;
            columns.CommandText = "PRAGMA table_info(reactifact_sessions);";
            using var reader = columns.ExecuteReader();
            while (reader.Read())
            {
                existingColumns.Add(reader.GetString(1));
            }
        }
        if (!existingColumns.Contains("revision"))
        {
            SqliteSchemaMigrations.Execute(connection, transaction,
                "ALTER TABLE reactifact_sessions ADD COLUMN revision INTEGER NOT NULL DEFAULT 0;");
        }
        if (!existingColumns.Contains("owner_id"))
        {
            SqliteSchemaMigrations.Execute(connection, transaction,
                "ALTER TABLE reactifact_sessions ADD COLUMN owner_id TEXT NULL;");
        }
    }

    private void EnsureSchema()
    {
        using var connection = Open();
        using (var wal = connection.CreateCommand())
        {
            wal.CommandText = "PRAGMA journal_mode=WAL;";
            wal.ExecuteNonQuery();
        }
        SqliteSchemaMigrations.Apply(connection, MigrationComponent, SchemaMigrations);
    }
}
