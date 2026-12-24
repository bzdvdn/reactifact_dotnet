using Microsoft.Data.Sqlite;

namespace Reactifact.Sqlite;

/// <summary>
/// SQLite-backed session store: one row per session holding the serialized
/// <see cref="Context"/> snapshot.
/// </summary>
public sealed class SqliteSessionStore : IConcurrentSessionStore
{
    private readonly object _gate = new();
    private readonly string _connectionString;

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
        EnsureSchema();
    }

    /// <inheritdoc />
    public void Save(string sessionId, Context context)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        ArgumentNullException.ThrowIfNull(context);
        var json = ContextSerializer.ToJson(context);
        lock (_gate)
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
    }

    /// <inheritdoc />
    public Context? Load(string sessionId) => LoadVersioned(sessionId, out _);

    /// <inheritdoc />
    public Context? LoadVersioned(string sessionId, out long revision)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        lock (_gate)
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
            return ContextSerializer.FromJson(reader.GetString(0));
        }
    }

    /// <inheritdoc />
    public bool TrySave(string sessionId, Context context, long? expectedRevision, out long revision)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        ArgumentNullException.ThrowIfNull(context);
        var json = ContextSerializer.ToJson(context);
        lock (_gate)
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
    }

    /// <inheritdoc />
    public bool Delete(string sessionId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = "DELETE FROM reactifact_sessions WHERE session_id = $id;";
            command.Parameters.AddWithValue("$id", sessionId);
            return command.ExecuteNonQuery() > 0;
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<string> List()
    {
        lock (_gate)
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
    }

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        return connection;
    }

    private void EnsureSchema()
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                CREATE TABLE IF NOT EXISTS reactifact_sessions (
                    session_id TEXT PRIMARY KEY NOT NULL,
                    json TEXT NOT NULL,
                    updated_at TEXT NOT NULL,
                    revision INTEGER NOT NULL DEFAULT 0
                );
                """;
            command.ExecuteNonQuery();
            using var columns = connection.CreateCommand();
            columns.CommandText = "PRAGMA table_info(reactifact_sessions);";
            var hasRevision = false;
            using (var reader = columns.ExecuteReader())
            {
                while (reader.Read())
                {
                    if (string.Equals(reader.GetString(1), "revision", StringComparison.OrdinalIgnoreCase))
                    {
                        hasRevision = true;
                        break;
                    }
                }
            }
            if (!hasRevision)
            {
                using var migrate = connection.CreateCommand();
                migrate.CommandText = "ALTER TABLE reactifact_sessions ADD COLUMN revision INTEGER NOT NULL DEFAULT 0;";
                migrate.ExecuteNonQuery();
            }
        }
    }
}
