using Microsoft.Data.Sqlite;
using Reactifact;

namespace Reactifact.Sqlite;

/// <summary>Persistent SQLite KV cache for exact LLM responses.</summary>
public sealed class SqliteLLMResponseCache : ILLMResponseCache
{
    private readonly string _connectionString;

    /// <summary>Creates/opens a SQLite-backed LLM response cache.</summary>
    public SqliteLLMResponseCache(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new ArgumentException("LLM cache path must be non-empty", nameof(path));
        }
        var directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }
        _connectionString = $"Data Source={path}";
        using var connection = new SqliteConnection(_connectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            "CREATE TABLE IF NOT EXISTS llm_cache (" +
            "key TEXT PRIMARY KEY, " +
            "value TEXT NOT NULL, " +
            "updated_at TEXT NOT NULL DEFAULT (datetime('now')))";
        command.ExecuteNonQuery();
    }

    /// <inheritdoc />
    public bool TryGet(string key, out string value)
    {
        using var connection = new SqliteConnection(_connectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT value FROM llm_cache WHERE key = $key";
        command.Parameters.AddWithValue("$key", key);
        var result = command.ExecuteScalar();
        if (result is string stored)
        {
            value = stored;
            return true;
        }
        value = "";
        return false;
    }

    /// <inheritdoc />
    public void Set(string key, string value)
    {
        using var connection = new SqliteConnection(_connectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            "INSERT INTO llm_cache (key, value) VALUES ($key, $value) " +
            "ON CONFLICT(key) DO UPDATE SET value = excluded.value, updated_at = datetime('now')";
        command.Parameters.AddWithValue("$key", key);
        command.Parameters.AddWithValue("$value", value);
        command.ExecuteNonQuery();
    }
}
