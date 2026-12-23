using System.Text.Json;
using Npgsql;

namespace Reactifact.Postgres;

/// <summary>
/// PostgreSQL-backed run trace store preserving save order in
/// <c>reactifact_traces</c>. Tables live in the <c>reactifact</c> schema by
/// default; pass <c>schema: "public"</c> or <c>schema: null</c> for
/// legacy/search_path tables.
/// </summary>
public sealed class PostgresTraceStore : ITraceStore
{
    private const string Table = "reactifact_traces";
    private readonly object _gate = new();
    private readonly string _connectionString;
    private readonly string? _schema;
    private bool _schemaReady;

    /// <summary>Creates a PostgreSQL trace store.</summary>
    /// <param name="connectionString">Npgsql connection string.</param>
    /// <param name="schema">Schema name (default <c>reactifact</c>); null keeps unqualified search_path tables.</param>
    public PostgresTraceStore(string connectionString, string? schema = PostgresSchema.DefaultSchema)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        _connectionString = connectionString;
        _schema = PostgresSchema.Validate(schema);
    }

    /// <summary>Configured PostgreSQL schema, or null for unqualified tables.</summary>
    public string? Schema => _schema;

    /// <inheritdoc />
    public void Save(RunTrace trace)
    {
        ArgumentNullException.ThrowIfNull(trace);
        ArgumentException.ThrowIfNullOrWhiteSpace(trace.Id);
        var json = JsonSerializer.Serialize(trace, JsonDefaults.Options);
        lock (_gate)
        {
            EnsureSchema();
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                INSERT INTO {TableName()} (trace_id, json)
                VALUES (@id, @json::jsonb)
                ON CONFLICT (trace_id) DO UPDATE SET json = EXCLUDED.json;
                """;
            command.Parameters.AddWithValue("id", trace.Id);
            command.Parameters.AddWithValue("json", json);
            command.ExecuteNonQuery();
        }
    }

    /// <inheritdoc />
    public RunTrace? Latest()
    {
        lock (_gate)
        {
            EnsureSchema();
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"SELECT json::text FROM {TableName()} ORDER BY seq DESC LIMIT 1;";
            return command.ExecuteScalar() is string json ? Deserialize(json) : null;
        }
    }

    /// <inheritdoc />
    public RunTrace? Get(string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        lock (_gate)
        {
            EnsureSchema();
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"SELECT json::text FROM {TableName()} WHERE trace_id = @id;";
            command.Parameters.AddWithValue("id", id);
            return command.ExecuteScalar() is string json ? Deserialize(json) : null;
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<RunTrace> List()
    {
        lock (_gate)
        {
            EnsureSchema();
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"SELECT json::text FROM {TableName()} ORDER BY seq;";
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
            EnsureSchema();
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"DELETE FROM {TableName()};";
            command.ExecuteNonQuery();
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
                seq BIGSERIAL PRIMARY KEY,
                trace_id TEXT NOT NULL UNIQUE,
                json JSONB NOT NULL
            );
            """;
        command.ExecuteNonQuery();
        transaction.Commit();
        _schemaReady = true;
    }

    private static RunTrace Deserialize(string json) =>
        JsonSerializer.Deserialize<RunTrace>(json, JsonDefaults.Options)
        ?? throw new InvalidOperationException("stored trace JSON is null");
}
