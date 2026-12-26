using System.Text.Json;
using Npgsql;
using NpgsqlTypes;

namespace Reactifact.Postgres;

/// <summary>
/// PostgreSQL-backed run trace store preserving save order in
/// <c>reactifact_traces</c> and durable reviewer tags in
/// <c>reactifact_tags</c>/<c>reactifact_run_tags</c>. Tables live in the
/// <c>reactifact</c> schema by default; pass <c>schema: "public"</c> or
/// <c>schema: null</c> for legacy/search_path tables.
/// </summary>
public sealed partial class PostgresTraceStore :
    IAsyncTraceStore,
    ITraceQueryStore,
    IAsyncTraceQueryStore,
    ITraceReviewStore,
    IAsyncTraceReviewStore,
    IAsyncTraceDeletionStore
{
    private readonly SemaphoreSlim _schemaGate = new(1, 1);
    private readonly string _connectionString;
    private readonly string? _schema;
    private readonly int? _maxTraces;
    private volatile bool _schemaReady;

    /// <summary>Creates a PostgreSQL trace store.</summary>
    /// <param name="connectionString">Npgsql connection string.</param>
    /// <param name="schema">Schema name (default <c>reactifact</c>); null keeps unqualified search_path tables.</param>
    /// <param name="maxTraces">Optional retention cap: after save the oldest traces beyond this count are deleted.</param>
    public PostgresTraceStore(
        string connectionString,
        string? schema = PostgresSchema.DefaultSchema,
        int? maxTraces = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        if (maxTraces is < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(maxTraces), "maxTraces must be positive or null");
        }
        _connectionString = connectionString;
        _schema = PostgresSchema.Validate(schema);
        _maxTraces = maxTraces;
    }

    /// <summary>Configured PostgreSQL schema, or null for unqualified tables.</summary>
    public string? Schema => _schema;

    /// <summary>Configured retention cap, when any.</summary>
    public int? MaxTraces => _maxTraces;

    /// <inheritdoc />
    public async ValueTask SaveAsync(RunTrace trace, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(trace);
        ArgumentException.ThrowIfNullOrWhiteSpace(trace.Id);
        var json = JsonSerializer.Serialize(trace, JsonDefaults.Options);
        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = new NpgsqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken)
            .ConfigureAwait(false);
        await using (var command = new NpgsqlCommand($"""
            INSERT INTO {TableName()} (trace_id, json)
            VALUES (@id, @json::jsonb)
            ON CONFLICT (trace_id) DO UPDATE SET json = EXCLUDED.json;
            """, connection, transaction))
        {
            command.Parameters.AddWithValue("id", trace.Id);
            command.Parameters.AddWithValue("json", json);
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        if (_maxTraces is { } max)
        {
            await using var prune = new NpgsqlCommand($"""
                DELETE FROM {TableName()}
                WHERE trace_id IN (
                    SELECT trace_id FROM {TableName()}
                    ORDER BY seq DESC OFFSET @max
                );
                """, connection, transaction);
            prune.Parameters.AddWithValue("max", max);
            await prune.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public void Save(RunTrace trace)
    {
        ArgumentNullException.ThrowIfNull(trace);
        ArgumentException.ThrowIfNullOrWhiteSpace(trace.Id);
        var json = JsonSerializer.Serialize(trace, JsonDefaults.Options);
        EnsureSchema();
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = $"""
                INSERT INTO {TableName()} (trace_id, json)
                VALUES (@id, @json::jsonb)
                ON CONFLICT (trace_id) DO UPDATE SET json = EXCLUDED.json;
                """;
            command.Parameters.AddWithValue("id", trace.Id);
            command.Parameters.AddWithValue("json", json);
            command.ExecuteNonQuery();
        }
        if (_maxTraces is { } max)
        {
            using var prune = connection.CreateCommand();
            prune.Transaction = transaction;
            prune.CommandText = $"""
                DELETE FROM {TableName()}
                WHERE trace_id IN (
                    SELECT trace_id FROM {TableName()}
                    ORDER BY seq DESC OFFSET @max
                );
                """;
            prune.Parameters.AddWithValue("max", max);
            prune.ExecuteNonQuery();
        }
        transaction.Commit();
    }

    private NpgsqlConnection Open()
    {
        var connection = new NpgsqlConnection(_connectionString);
        connection.Open();
        return connection;
    }

    private string TableName() => PostgresTraceSchema.TableName(_schema);

    private string TagTableName() => PostgresTraceSchema.TagTableName(_schema);

    private string RunTagTableName() => PostgresTraceSchema.RunTagTableName(_schema);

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
            PostgresTraceSchema.Ensure(connection, transaction, _schema);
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
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            await PostgresTraceSchema.EnsureAsync(connection, transaction, _schema, cancellationToken)
                .ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            _schemaReady = true;
        }
        finally
        {
            _schemaGate.Release();
        }
    }

    private static DateTimeOffset? ReadTime(NpgsqlDataReader reader, int ordinal)
    {
        if (reader.IsDBNull(ordinal))
        {
            return null;
        }
        var value = reader.GetValue(ordinal);
        return value switch
        {
            DateTimeOffset offset => offset,
            DateTime dateTime => new DateTimeOffset(
                dateTime.Kind == DateTimeKind.Utc ? dateTime : dateTime.ToUniversalTime(),
                TimeSpan.Zero),
            _ => null,
        };
    }

    private static RunTrace Deserialize(string json) =>
        JsonSerializer.Deserialize<RunTrace>(json, JsonDefaults.Options)
        ?? throw new InvalidOperationException("stored trace JSON is null");
}
