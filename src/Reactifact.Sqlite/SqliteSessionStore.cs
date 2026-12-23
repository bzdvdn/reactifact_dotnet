using Microsoft.Data.Sqlite;

namespace Reactifact.Sqlite;

/// <summary>
/// SQLite-backed session store: one row per session holding the serialized
/// <see cref="Context"/> snapshot.
/// </summary>
public sealed class SqliteSessionStore : ISessionStore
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
                INSERT INTO reactifact_sessions (session_id, json, updated_at)
                VALUES ($id, $json, $at)
                ON CONFLICT(session_id) DO UPDATE SET
                    json = excluded.json,
                    updated_at = excluded.updated_at;
                """;
            command.Parameters.AddWithValue("$id", sessionId);
            command.Parameters.AddWithValue("$json", json);
            command.Parameters.AddWithValue("$at", DateTimeOffset.UtcNow.ToString("O"));
            command.ExecuteNonQuery();
        }
    }

    /// <inheritdoc />
    public Context? Load(string sessionId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT json FROM reactifact_sessions WHERE session_id = $id;";
            command.Parameters.AddWithValue("$id", sessionId);
            return command.ExecuteScalar() is string json ? ContextSerializer.FromJson(json) : null;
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
                    updated_at TEXT NOT NULL
                );
                """;
            command.ExecuteNonQuery();
        }
    }
}
