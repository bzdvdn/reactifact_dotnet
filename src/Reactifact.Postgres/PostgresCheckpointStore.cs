using Npgsql;

namespace Reactifact.Postgres;

/// <summary>
/// PostgreSQL-backed single-blob checkpoint store (workspace-style
/// <see cref="ICheckpointStore"/>) in <c>reactifact_checkpoints</c>.
/// </summary>
public sealed class PostgresCheckpointStore : IAsyncCheckpointStore
{
    private const string Table = "reactifact_checkpoints";
    private const string MigrationComponent = "checkpoints";
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly SemaphoreSlim _schemaGate = new(1, 1);
    private readonly string _connectionString;
    private readonly string? _schema;
    private volatile bool _schemaReady;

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
        _gate.Wait();
        try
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
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public async ValueTask SaveAsync(Context context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        var json = ContextSerializer.ToJson(context);
        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = new NpgsqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand($"""
            INSERT INTO {TableName()} (id, json, updated_at)
            VALUES (1, @json::jsonb, @at)
            ON CONFLICT (id) DO UPDATE SET
                json = EXCLUDED.json,
                updated_at = EXCLUDED.updated_at;
            """, connection);
        command.Parameters.AddWithValue("json", json);
        command.Parameters.AddWithValue("at", DateTimeOffset.UtcNow);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public Context? Load()
    {
        _gate.Wait();
        try
        {
            EnsureSchema();
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"SELECT json::text FROM {TableName()} WHERE id = 1;";
            return command.ExecuteScalar() is string json ? ContextSerializer.FromJson(json) : null;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public async ValueTask<Context?> LoadAsync(CancellationToken cancellationToken = default)
    {
        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = new NpgsqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            $"SELECT json::text FROM {TableName()} WHERE id = 1;", connection);
        var result = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return result is string json ? ContextSerializer.FromJson(json) : null;
    }

    /// <inheritdoc />
    public bool Delete()
    {
        _gate.Wait();
        try
        {
            EnsureSchema();
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"DELETE FROM {TableName()} WHERE id = 1;";
            return command.ExecuteNonQuery() > 0;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public async ValueTask<bool> DeleteAsync(CancellationToken cancellationToken = default)
    {
        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = new NpgsqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            $"DELETE FROM {TableName()} WHERE id = 1;", connection);
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) > 0;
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
        _schemaGate.Wait();
        try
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
        finally
        {
            _schemaGate.Release();
        }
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
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken)
                .ConfigureAwait(false);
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
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            _schemaReady = true;
        }
        finally
        {
            _schemaGate.Release();
        }
    }
}
