using System.Text.Json;
using Microsoft.Data.Sqlite;
using Reactifact.Internal;

namespace Reactifact.Sqlite;

/// <summary>
/// SQLite-backed session store: one row per session holding the JSON snapshot
/// plus an append-only delta log (<c>reactifact_session_log</c>) and an
/// optimistic revision column. Subsequent saves append differences and the
/// snapshot is compacted after <c>compactEvery</c> appends (default 100).
/// </summary>
public sealed class SqliteSessionStore : IAsyncConcurrentSessionStore, ISessionOwnerStore, ISessionLockProvider
{
    private readonly string _connectionString;
    private readonly string _lockPrefix;
    private readonly int? _compactEvery;

    /// <summary>Opens (or creates) a SQLite database file for sessions.</summary>
    /// <param name="databasePath">Path to the SQLite database file.</param>
    /// <param name="compactEvery">Append entries before snapshot compaction (default 100); null disables automatic compaction.</param>
    public SqliteSessionStore(string databasePath, int? compactEvery = 100)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        if (compactEvery is < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(compactEvery), "compactEvery must be positive or null");
        }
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
        _lockPrefix = fullPath;
        _compactEvery = compactEvery;
        EnsureSchema();
    }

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
        using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        using var transaction = connection.BeginTransaction();
        var (baseJson, baseRevision) = await LoadBaseInfoAsync(
            connection, transaction, sessionId, cancellationToken).ConfigureAwait(false);
        await SaveCoreAsync(connection, transaction, sessionId, context, baseJson, baseRevision, cancellationToken)
            .ConfigureAwait(false);
        transaction.Commit();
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
        using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        using var transaction = connection.BeginTransaction();
        var (baseJson, revision) = await LoadBaseInfoAsync(
            connection, transaction, sessionId, cancellationToken).ConfigureAwait(false);
        if (baseJson is null)
        {
            transaction.Commit();
            return (null, 0);
        }
        var deltas = new List<SessionDelta>();
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = """
                SELECT entry FROM reactifact_session_log
                WHERE session_id = $id ORDER BY seq;
                """;
            command.Parameters.AddWithValue("$id", sessionId);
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
        transaction.Commit();
        var context = deltas.Count == 0
            ? ContextSerializer.FromJson(baseJson)
            : ContextSerializer.FromSnapshot(SessionDeltaMerger.Merge(baseJson, deltas));
        return (context, revision);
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
        using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        using var transaction = connection.BeginTransaction();
        var (baseJson, baseRevision) = await LoadBaseInfoAsync(
            connection, transaction, sessionId, cancellationToken).ConfigureAwait(false);
        if (expectedRevision is null)
        {
            if (baseJson is not null)
            {
                return (false, 0);
            }
        }
        else
        {
            if (baseJson is null || baseRevision != expectedRevision.Value)
            {
                return (false, 0);
            }
        }
        var revision = await SaveCoreAsync(
            connection, transaction, sessionId, context, baseJson, baseRevision, cancellationToken)
            .ConfigureAwait(false);
        transaction.Commit();
        return (true, revision);
    }

    /// <inheritdoc />
    public bool Delete(string sessionId) =>
        DeleteAsync(sessionId).AsTask().GetAwaiter().GetResult();

    /// <inheritdoc />
    public async ValueTask<bool> DeleteAsync(string sessionId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        using var transaction = connection.BeginTransaction();
        using (var log = connection.CreateCommand())
        {
            log.Transaction = transaction;
            log.CommandText = "DELETE FROM reactifact_session_log WHERE session_id = $id;";
            log.Parameters.AddWithValue("$id", sessionId);
            await log.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "DELETE FROM reactifact_sessions WHERE session_id = $id;";
        command.Parameters.AddWithValue("$id", sessionId);
        var removed = await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) > 0;
        transaction.Commit();
        return removed;
    }

    /// <inheritdoc />
    public IReadOnlyList<string> List() => ListAsync().AsTask().GetAwaiter().GetResult();

    /// <inheritdoc />
    public async ValueTask<string?> GetOwnerAsync(string sessionId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT owner_id FROM reactifact_sessions WHERE session_id = $id;";
        command.Parameters.AddWithValue("$id", sessionId);
        var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return value is string owner && owner.Length > 0 ? owner : null;
    }

    /// <inheritdoc />
    public async ValueTask<bool> TryClaimOwnerAsync(string sessionId, string ownerId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerId);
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

    /// <inheritdoc />
    public async ValueTask RemoveOwnerAsync(string sessionId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE reactifact_sessions SET owner_id = NULL WHERE session_id = $id;";
        command.Parameters.AddWithValue("$id", sessionId);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<string>> ListAsync(CancellationToken cancellationToken = default)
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

    /// <inheritdoc />
    public async ValueTask<IAsyncDisposable> AcquireLockAsync(string sessionId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        var lockPath = _lockPrefix + "." + EncodeSessionId(sessionId) + ".turn.lock";
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (true)
        {
            try
            {
                var stream = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                return new TurnLock(stream);
            }
            catch (IOException) when (DateTime.UtcNow < deadline)
            {
                await Task.Delay(10, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private async ValueTask<(string? Json, long Revision)> LoadBaseInfoAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string sessionId,
        CancellationToken cancellationToken)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT json, revision FROM reactifact_sessions WHERE session_id = $id;";
        command.Parameters.AddWithValue("$id", sessionId);
        using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? (reader.GetString(0), reader.GetInt64(1))
            : (null, 0);
    }

    private async ValueTask<long> SaveCoreAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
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
        var timestamp = DateTimeOffset.UtcNow.ToString("O");
        if (needsSnapshot)
        {
            using var upsert = connection.CreateCommand();
            upsert.Transaction = transaction;
            upsert.CommandText = """
                INSERT INTO reactifact_sessions (session_id, json, updated_at, revision)
                VALUES ($id, $json, $at, $rev)
                ON CONFLICT(session_id) DO UPDATE SET
                    json = excluded.json,
                    updated_at = excluded.updated_at,
                    revision = excluded.revision;
                """;
            upsert.Parameters.AddWithValue("$id", sessionId);
            upsert.Parameters.AddWithValue("$json", ContextSerializer.ToJson(context));
            upsert.Parameters.AddWithValue("$at", timestamp);
            upsert.Parameters.AddWithValue("$rev", nextRevision);
            await upsert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            using var clear = connection.CreateCommand();
            clear.Transaction = transaction;
            clear.CommandText = "DELETE FROM reactifact_session_log WHERE session_id = $id;";
            clear.Parameters.AddWithValue("$id", sessionId);
            await clear.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        else
        {
            var delta = SessionDelta.FromSnapshots(baseSnapshot!, current);
            using var append = connection.CreateCommand();
            append.Transaction = transaction;
            append.CommandText = """
                INSERT INTO reactifact_session_log (session_id, entry)
                VALUES ($id, $entry);
                """;
            append.Parameters.AddWithValue("$id", sessionId);
            append.Parameters.AddWithValue("$entry", JsonSerializer.Serialize(delta, JsonDefaults.Options));
            await append.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            using var touch = connection.CreateCommand();
            touch.Transaction = transaction;
            touch.CommandText = """
                UPDATE reactifact_sessions
                SET updated_at = $at, revision = $rev
                WHERE session_id = $id;
                """;
            touch.Parameters.AddWithValue("$at", timestamp);
            touch.Parameters.AddWithValue("$rev", nextRevision);
            touch.Parameters.AddWithValue("$id", sessionId);
            await touch.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        return nextRevision;
    }

    private static async ValueTask<int> CountLogAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string sessionId,
        CancellationToken cancellationToken)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT COUNT(*) FROM reactifact_session_log WHERE session_id = $id;";
        command.Parameters.AddWithValue("$id", sessionId);
        var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return Convert.ToInt32(value);
    }

    private static string EncodeSessionId(string sessionId) =>
        Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(sessionId))
            .Replace('+', '-').Replace('/', '_').TrimEnd('=');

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
        new(2, "append-only session log for delta saves", ApplySessionLog),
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

    private static void ApplySessionLog(SqliteConnection connection, SqliteTransaction transaction)
    {
        SqliteSchemaMigrations.Execute(connection, transaction, """
            CREATE TABLE IF NOT EXISTS reactifact_session_log (
                seq INTEGER PRIMARY KEY AUTOINCREMENT,
                session_id TEXT NOT NULL,
                entry TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS idx_reactifact_session_log_session
                ON reactifact_session_log(session_id, seq);
            """);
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
