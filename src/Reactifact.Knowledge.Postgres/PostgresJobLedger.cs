using Reactifact.Postgres;
using System.Globalization;
using System.Text.Json;
using Npgsql;
using Reactifact.Knowledge;

namespace Reactifact.Knowledge.Postgres;

/// <summary>Shared PostgreSQL job ledger for a knowledge worker fleet.</summary>
public sealed class PostgresJobLedger : IJobLedger
{
    private const string Table = "knowledge_jobs";
    private const string MigrationComponent = "knowledge.jobs";
    private readonly SemaphoreSlim _schemaGate = new(1, 1);
    private readonly string _connectionString;
    private readonly string? _schema;
    private volatile bool _schemaReady;

    /// <summary>Creates a PostgreSQL job ledger.</summary>
    /// <param name="connectionString">Npgsql connection string.</param>
    /// <param name="schema">Schema name (default <c>reactifact</c>); null keeps unqualified search_path tables.</param>
    public PostgresJobLedger(string connectionString, string? schema = PostgresSchema.DefaultSchema)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        _connectionString = connectionString;
        _schema = PostgresSchema.Validate(schema);
    }

    /// <summary>Configured PostgreSQL schema, or null for unqualified tables.</summary>
    public string? Schema => _schema;

    /// <inheritdoc />
    public async ValueTask<JobRecord?> EnqueueAsync(IngestSpec spec, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(spec);
        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
        var jobId = Guid.NewGuid().ToString("N");
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var command = connection.CreateCommand();
            command.CommandText = $"""
                INSERT INTO {TableName()} (id, source_id, status, enqueued_at)
                VALUES (@id, @source, @status, @at);
                """;
            command.Parameters.AddWithValue("id", jobId);
            command.Parameters.AddWithValue("source", spec.SourceId);
            command.Parameters.AddWithValue("status", JobStatus.Queued.ToWireValue());
            command.Parameters.AddWithValue("at", DateTimeOffset.UtcNow);
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            return null;
        }
        return await GetAsync(jobId, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask<JobRecord?> ClaimAsync(string jobId, string worker, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(jobId);
        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = $"""
            UPDATE {TableName()}
            SET status = @running,
                attempt = attempt + 1,
                started_at = COALESCE(started_at, @at),
                heartbeat_at = @at,
                worker = @worker
            WHERE id = @id AND status = @queued;
            """;
        command.Parameters.AddWithValue("running", JobStatus.Running.ToWireValue());
        command.Parameters.AddWithValue("at", DateTimeOffset.UtcNow);
        command.Parameters.AddWithValue("worker", worker ?? "");
        command.Parameters.AddWithValue("id", jobId);
        command.Parameters.AddWithValue("queued", JobStatus.Queued.ToWireValue());
        var changed = await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        return changed > 0 ? await GetAsync(jobId, cancellationToken).ConfigureAwait(false) : null;
    }

    /// <inheritdoc />
    public async ValueTask HeartbeatAsync(string jobId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(jobId);
        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = $"UPDATE {TableName()} SET heartbeat_at = @at WHERE id = @id";
        command.Parameters.AddWithValue("at", DateTimeOffset.UtcNow);
        command.Parameters.AddWithValue("id", jobId);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask FinishAsync(string jobId, IngestReport report, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(jobId);
        ArgumentNullException.ThrowIfNull(report);
        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
        var stats = new Dictionary<string, object?>
        {
            ["documents_ingested"] = report.DocumentsIngested,
            ["chunks_indexed"] = report.ChunksIndexed,
            ["source_id"] = report.SourceId,
            ["duration_ms"] = report.DurationMs,
            ["embed_cache_hits"] = report.EmbedCacheHits,
            ["embed_cache_misses"] = report.EmbedCacheMisses,
            ["documents_changed"] = report.DocumentsChanged,
            ["documents_skipped"] = report.DocumentsSkipped,
            ["documents_deleted"] = report.DocumentsDeleted,
            ["documents_failed"] = report.DocumentsFailed,
            ["failures"] = report.Failures.Select(failure => new Dictionary<string, object?>
            {
                ["uri"] = failure.Uri,
                ["stage"] = failure.Stage,
                ["error"] = failure.Error,
            }).ToArray(),
            ["error"] = report.Error,
            ["skipped"] = report.Skipped,
            ["reason"] = report.Reason,
            ["status"] = report.Status.ToString().ToLowerInvariant(),
        };
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = $"""
            UPDATE {TableName()}
            SET status = @status, finished_at = @at, stats = @stats::jsonb
            WHERE id = @id;
            """;
        command.Parameters.AddWithValue("status", report.Status.ToString().ToLowerInvariant());
        command.Parameters.AddWithValue("at", DateTimeOffset.UtcNow);
        command.Parameters.AddWithValue("stats", JsonSerializer.Serialize(stats, JsonDefaults.Options));
        command.Parameters.AddWithValue("id", jobId);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask FailAsync(string jobId, string error, string kind, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(jobId);
        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = $"""
            UPDATE {TableName()}
            SET status = @status, finished_at = @at, error = @error, error_kind = @kind
            WHERE id = @id;
            """;
        command.Parameters.AddWithValue("status", JobStatus.Failed.ToWireValue());
        command.Parameters.AddWithValue("at", DateTimeOffset.UtcNow);
        command.Parameters.AddWithValue("error", error);
        command.Parameters.AddWithValue("kind", kind);
        command.Parameters.AddWithValue("id", jobId);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask CancelAsync(string jobId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(jobId);
        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = $"UPDATE {TableName()} SET cancel_requested = TRUE WHERE id = @id";
        command.Parameters.AddWithValue("id", jobId);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask CancelledAsync(string jobId, string reason = "cancelled", CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(jobId);
        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = $"""
            UPDATE {TableName()}
            SET status = @status, finished_at = @at, error = @error, cancel_requested = TRUE
            WHERE id = @id;
            """;
        command.Parameters.AddWithValue("status", JobStatus.Cancelled.ToWireValue());
        command.Parameters.AddWithValue("at", DateTimeOffset.UtcNow);
        command.Parameters.AddWithValue("error", reason);
        command.Parameters.AddWithValue("id", jobId);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask<JobRecord?> GetAsync(string jobId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(jobId);
        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT {Columns} FROM {TableName()} WHERE id = @id";
        command.Parameters.AddWithValue("id", jobId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? ReadRecord(reader) : null;
    }

    /// <inheritdoc />
    public async ValueTask<JobRecord?> ActiveAsync(string sourceId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceId);
        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT {Columns} FROM {TableName()} WHERE source_id = @source AND status IN ('queued', 'running') ORDER BY enqueued_at DESC LIMIT 1";
        command.Parameters.AddWithValue("source", sourceId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? ReadRecord(reader) : null;
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<JobRecord>> ListAsync(string? sourceId = null, string? status = null, int limit = 50, CancellationToken cancellationToken = default)
    {
        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        var clauses = new List<string>();
        if (!string.IsNullOrWhiteSpace(sourceId))
        {
            clauses.Add("source_id = @source");
            command.Parameters.AddWithValue("source", sourceId);
        }
        if (!string.IsNullOrWhiteSpace(status))
        {
            clauses.Add("status = @status");
            command.Parameters.AddWithValue("status", status.ToLowerInvariant());
        }
        var where = clauses.Count == 0 ? "" : " WHERE " + string.Join(" AND ", clauses);
        command.CommandText = $"SELECT {Columns} FROM {TableName()}{where} ORDER BY enqueued_at DESC LIMIT @limit";
        command.Parameters.AddWithValue("limit", Math.Max(1, limit));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var items = new List<JobRecord>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            items.Add(ReadRecord(reader));
        }
        return items;
    }

    private const string Columns =
        "id, source_id, status, attempt, enqueued_at, started_at, finished_at, heartbeat_at, worker, cancel_requested, error, error_kind, stats::text";

    private async Task EnsureSchemaAsync(CancellationToken cancellationToken)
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
            await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            await PostgresSchema.EnsureAsync(connection, transaction, _schema, [Table], [Table], cancellationToken)
                .ConfigureAwait(false);
            await PostgresSchema.MigrateAsync(connection, transaction, _schema, MigrationComponent, Migrations(),
                cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            _schemaReady = true;
        }
        finally
        {
            _schemaGate.Release();
        }
    }

    private PostgresMigration[] Migrations() =>
    [
        new(1, "knowledge jobs baseline", $$"""
            CREATE TABLE IF NOT EXISTS {{TableName()}} (
                id               TEXT PRIMARY KEY,
                source_id        TEXT NOT NULL,
                status           TEXT NOT NULL,
                attempt          INTEGER NOT NULL DEFAULT 0,
                enqueued_at      TIMESTAMPTZ NOT NULL,
                started_at       TIMESTAMPTZ,
                finished_at      TIMESTAMPTZ,
                heartbeat_at     TIMESTAMPTZ,
                worker           TEXT NOT NULL DEFAULT '',
                cancel_requested BOOLEAN NOT NULL DEFAULT FALSE,
                error            TEXT,
                error_kind       TEXT,
                stats            JSONB NOT NULL DEFAULT '{}'::jsonb
            );
            CREATE UNIQUE INDEX IF NOT EXISTS knowledge_one_active
                ON {{TableName()}}(source_id)
                WHERE status IN ('queued', 'running');
            CREATE INDEX IF NOT EXISTS knowledge_jobs_source
                ON {{TableName()}}(source_id, enqueued_at DESC);
            """),
    ];

    private static JobRecord ReadRecord(NpgsqlDataReader reader)
    {
        var stats = new Dictionary<string, object?>(StringComparer.Ordinal);
        try
        {
            var raw = reader.IsDBNull(12) ? "" : reader.GetString(12);
            if (!string.IsNullOrWhiteSpace(raw))
            {
                var parsed = JsonSerializer.Deserialize<Dictionary<string, object?>>(raw, JsonDefaults.Options);
                if (parsed is not null)
                {
                    stats = parsed;
                }
            }
        }
        catch (JsonException)
        {
            stats = new Dictionary<string, object?>(StringComparer.Ordinal);
        }
        return new JobRecord
        {
            Id = reader.GetString(0),
            SourceId = reader.GetString(1),
            Status = JobStatusExtensions.ParseJobStatus(reader.GetString(2)),
            Attempt = reader.GetInt32(3),
            EnqueuedAt = reader.IsDBNull(4) ? null : reader.GetFieldValue<DateTimeOffset>(4),
            StartedAt = reader.IsDBNull(5) ? null : reader.GetFieldValue<DateTimeOffset>(5),
            FinishedAt = reader.IsDBNull(6) ? null : reader.GetFieldValue<DateTimeOffset>(6),
            HeartbeatAt = reader.IsDBNull(7) ? null : reader.GetFieldValue<DateTimeOffset>(7),
            Worker = reader.IsDBNull(8) ? "" : reader.GetString(8),
            CancelRequested = !reader.IsDBNull(9) && reader.GetBoolean(9),
            Error = reader.IsDBNull(10) ? null : reader.GetString(10),
            ErrorKind = reader.IsDBNull(11) ? null : reader.GetString(11),
            Stats = stats,
        };
    }

    private async Task<NpgsqlConnection> OpenAsync(CancellationToken cancellationToken)
    {
        var connection = new NpgsqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        return connection;
    }

    private string TableName() => PostgresSchema.Qualified(_schema, Table);
}
