using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Reactifact.Sqlite;

/// <summary>SQLite-backed run trace store preserving save order.</summary>
public sealed class SqliteTraceStore : ITraceStore
{
    private readonly object _gate = new();
    private readonly string _connectionString;

    /// <summary>Opens (or creates) a SQLite database file for run traces.</summary>
    /// <param name="databasePath">Path to the SQLite database file.</param>
    public SqliteTraceStore(string databasePath)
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
    public void Save(RunTrace trace)
    {
        ArgumentNullException.ThrowIfNull(trace);
        ArgumentException.ThrowIfNullOrWhiteSpace(trace.Id);
        var json = JsonSerializer.Serialize(trace, JsonDefaults.Options);
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO reactifact_traces (trace_id, json)
                VALUES ($id, $json)
                ON CONFLICT(trace_id) DO UPDATE SET json = excluded.json;
                """;
            command.Parameters.AddWithValue("$id", trace.Id);
            command.Parameters.AddWithValue("$json", json);
            command.ExecuteNonQuery();
        }
    }

    /// <inheritdoc />
    public RunTrace? Latest()
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT json FROM reactifact_traces ORDER BY seq DESC LIMIT 1;";
            return command.ExecuteScalar() is string json ? Deserialize(json) : null;
        }
    }

    /// <inheritdoc />
    public RunTrace? Get(string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT json FROM reactifact_traces WHERE trace_id = $id;";
            command.Parameters.AddWithValue("$id", id);
            return command.ExecuteScalar() is string json ? Deserialize(json) : null;
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<RunTrace> List()
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT json FROM reactifact_traces ORDER BY seq;";
            using var reader = command.ExecuteReader();
            var traces = new List<RunTrace>();
            while (reader.Read())
            {
                traces.Add(Deserialize(reader.GetString(0)));
            }
            return traces;
        }
    }

    /// <inheritdoc />
    public void Clear()
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = "DELETE FROM reactifact_traces;";
            command.ExecuteNonQuery();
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
                CREATE TABLE IF NOT EXISTS reactifact_traces (
                    seq INTEGER PRIMARY KEY AUTOINCREMENT,
                    trace_id TEXT NOT NULL UNIQUE,
                    json TEXT NOT NULL
                );
                """;
            command.ExecuteNonQuery();
        }
    }

    private static RunTrace Deserialize(string json) =>
        JsonSerializer.Deserialize<RunTrace>(json, JsonDefaults.Options)
        ?? throw new InvalidOperationException("stored trace JSON is null");
}
