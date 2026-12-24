using Npgsql;

namespace Reactifact.Postgres;

/// <summary>
/// PostgreSQL-backed single-blob checkpoint store (workspace-style
/// <see cref="ICheckpointStore"/>) in <c>reactifact_checkpoints</c>.
/// </summary>
public sealed class PostgresCheckpointStore : ICheckpointStore
{
    private const string Table = "reactifact_checkpoints";
    private const string MigrationComponent = "checkpoints";
    private readonly object _gate = new();
    private readonly string _connectionString;
    private readonly string? _schema;
    private bool _schemaReady;

    /// <summary>Creates a PostgreSQL checkpoint store.</summary>
    /// <param name="connectionString">Npgsql connection string.</param>
    /// <param name="schema">Schema name (default <c>reactifact</c>); null keeps unqualified search_path tables.</param>
    public PostgresCheckpointStore(string connectionString, string? schema = PostgresSchema.DefaultSchema)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        _connectionString = connectionString;
        _schema = PostgresSchema.Validate(schema);
    }

    /// <summary>Configured PostgreSQL schema, or null for unqualified tables.</summary>
    public string? Schema => _schema;

    /// <inheritdoc />
    public void Save(Context context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var json = ContextSerializer.ToJson(context);
        lock (_gate)
        {
            EnsureSchema();
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                INSERT INTO {TableName()} (id, json, updated_at)
                VALUES (1, @json::jsonb, @at)
                ON CONFLICT (id) DO UPDATE SET
                    json = EXCLUDED.json,
                    updated_at = EXCLUDED.updated_at;
                """;
            command.Parameters.AddWithValue("json", json);
            command.Parameters.AddWithValue("at", DateTimeOffset.UtcNow);
            command.ExecuteNonQuery();
        }
    }

    /// <inheritdoc />
    public Context? Load()
    {
        lock (_gate)
        {
            EnsureSchema();
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"SELECT json::text FROM {TableName()} WHERE id = 1;";
            return command.ExecuteScalar() is string json ? ContextSerializer.FromJson(json) : null;
        }
    }

    /// <inheritdoc />
    public bool Delete()
    {
        lock (_gate)
        {
            EnsureSchema();
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"DELETE FROM {TableName()} WHERE id = 1;";
            return command.ExecuteNonQuery() > 0;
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
        PostgresSchema.Migrate(connection, transaction, _schema, MigrationComponent,
        [
            new(1, "checkpoints baseline", $"""
                CREATE TABLE IF NOT EXISTS {TableName()} (
                    id INTEGER PRIMARY KEY CHECK (id = 1),
                    json JSONB NOT NULL,
                    updated_at TIMESTAMPTZ NOT NULL
                );
                """),
        ]);
        transaction.Commit();
        _schemaReady = true;
    }
}
