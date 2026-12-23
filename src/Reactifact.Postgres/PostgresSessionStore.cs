using Npgsql;

namespace Reactifact.Postgres;

/// <summary>
/// PostgreSQL-backed session store: one <c>reactifact_sessions</c> row per
/// session holding the serialized <see cref="Context"/> snapshot. Tables live
/// in the <c>reactifact</c> schema by default; pass <c>schema: "public"</c> or
/// <c>schema: null</c> for legacy/search_path tables.
/// </summary>
public sealed class PostgresSessionStore : ISessionStore
{
    private const string Table = "reactifact_sessions";
    private readonly object _gate = new();
    private readonly string _connectionString;
    private readonly string? _schema;
    private bool _schemaReady;

    /// <summary>Creates a PostgreSQL session store.</summary>
    /// <param name="connectionString">Npgsql connection string.</param>
    /// <param name="schema">Schema name (default <c>reactifact</c>); null keeps unqualified search_path tables.</param>
    public PostgresSessionStore(string connectionString, string? schema = PostgresSchema.DefaultSchema)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        _connectionString = connectionString;
        _schema = PostgresSchema.Validate(schema);
    }

    /// <summary>Configured PostgreSQL schema, or null for unqualified tables.</summary>
    public string? Schema => _schema;

    /// <inheritdoc />
    public void Save(string sessionId, Context context)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        ArgumentNullException.ThrowIfNull(context);
        var json = ContextSerializer.ToJson(context);
        lock (_gate)
        {
            EnsureSchema();
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                INSERT INTO {TableName()} (session_id, json, updated_at)
                VALUES (@id, @json::jsonb, @at)
                ON CONFLICT (session_id) DO UPDATE SET
                    json = EXCLUDED.json,
                    updated_at = EXCLUDED.updated_at;
                """;
            command.Parameters.AddWithValue("id", sessionId);
            command.Parameters.AddWithValue("json", json);
            command.Parameters.AddWithValue("at", DateTimeOffset.UtcNow);
            command.ExecuteNonQuery();
        }
    }

    /// <inheritdoc />
    public Context? Load(string sessionId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        lock (_gate)
        {
            EnsureSchema();
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"SELECT json::text FROM {TableName()} WHERE session_id = @id;";
            command.Parameters.AddWithValue("id", sessionId);
            return command.ExecuteScalar() is string json ? ContextSerializer.FromJson(json) : null;
        }
    }

    /// <inheritdoc />
    public bool Delete(string sessionId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        lock (_gate)
        {
            EnsureSchema();
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"DELETE FROM {TableName()} WHERE session_id = @id;";
            command.Parameters.AddWithValue("id", sessionId);
            return command.ExecuteNonQuery() > 0;
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<string> List()
    {
        lock (_gate)
        {
            EnsureSchema();
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"SELECT session_id FROM {TableName()} ORDER BY session_id;";
            using var reader = command.ExecuteReader();
            var ids = new List<string>();
            while (reader.Read())
            {
                ids.Add(reader.GetString(0));
            }
            return ids;
        }
    }

    private NpgsqlConnection Open()
    {
        var connection = new NpgsqlConnection(_connectionString);
        connection.Open();
        return connection;
    }

    private string TableName() => PostgresSchema.Qualified(_schema, Table);

    private void EnsureSchema()
    {
        if (_schemaReady)
        {
            return;
        }
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        PostgresSchema.Ensure(connection, transaction, _schema, [Table], [Table]);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            CREATE TABLE IF NOT EXISTS {TableName()} (
                session_id TEXT PRIMARY KEY NOT NULL,
                json JSONB NOT NULL,
                updated_at TIMESTAMPTZ NOT NULL
            );
            """;
        command.ExecuteNonQuery();
        transaction.Commit();
        _schemaReady = true;
    }
}
