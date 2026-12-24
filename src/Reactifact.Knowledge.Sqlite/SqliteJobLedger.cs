using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Reactifact.Internal;

namespace Reactifact.Knowledge;

/// <summary>Job ledger in one SQLite file (default used by the CLI is <c>.knowledge/jobs.sqlite3</c>).</summary>
public sealed class SqliteJobLedger : IJobLedger
{
    private const string MigrationComponent = "knowledge.jobs";

    private static readonly SqliteMigration[] SchemaMigrations =
    [
        new(1, "knowledge jobs baseline",
            (connection, transaction) => SqliteSchemaMigrations.Execute(connection, transaction, """
                CREATE TABLE IF NOT EXISTS knowledge_jobs (
                    id               TEXT PRIMARY KEY,
                    source_id        TEXT NOT NULL,
                    status           TEXT NOT NULL,
                    attempt          INTEGER NOT NULL DEFAULT 0,
                    enqueued_at      TEXT NOT NULL,
                    started_at       TEXT,
                    finished_at      TEXT,
                    heartbeat_at     TEXT,
                    worker           TEXT NOT NULL DEFAULT '',
                    cancel_requested INTEGER NOT NULL DEFAULT 0,
                    error            TEXT,
                    error_kind       TEXT,
                    stats            TEXT NOT NULL DEFAULT '{}'
                );
                CREATE UNIQUE INDEX IF NOT EXISTS knowledge_one_active
                    ON knowledge_jobs(source_id)
                    WHERE status IN ('queued', 'running');
                CREATE INDEX IF NOT EXISTS knowledge_jobs_source
                    ON knowledge_jobs(source_id, enqueued_at DESC);
                """)),
    ];

    private readonly object _gate = new();
    private readonly string _path;

    /// <summary>Creates a SQLite job ledger and ensures its schema.</summary>
    public SqliteJobLedger(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        _path = System.IO.Path.GetFullPath(path);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(_path)!);
        lock (_gate)
        {
            using var connection = Open();
            SqliteSchemaMigrations.Apply(connection, MigrationComponent, SchemaMigrations);
        }
    }

    /// <summary>Path of the SQLite database file.</summary>
    public string Path => _path;

    /// <inheritdoc />
    public ValueTask<JobRecord?> EnqueueAsync(IngestSpec spec, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(spec);
        cancellationToken.ThrowIfCancellationRequested();
        var jobId = Guid.NewGuid().ToString("N");
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO knowledge_jobs (id, source_id, status, enqueued_at)
                VALUES ($id, $source, $status, $at)
                """;
            command.Parameters.AddWithValue("$id", jobId);
            command.Parameters.AddWithValue("$source", spec.SourceId);
            command.Parameters.AddWithValue("$status", JobStatus.Queued.ToWireValue());
            command.Parameters.AddWithValue("$at", Now());
            try
            {
                command.ExecuteNonQuery();
            }
            catch (SqliteException ex) when (ex.SqliteErrorCode == 19)
            {
                return ValueTask.FromResult<JobRecord?>(null);
            }
            return ValueTask.FromResult<JobRecord?>(GetLocked(connection, jobId));
        }
    }

    /// <inheritdoc />
    public ValueTask<JobRecord?> ClaimAsync(string jobId, string worker, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(jobId);
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE knowledge_jobs
                SET status = $running,
                    attempt = attempt + 1,
                    started_at = COALESCE(started_at, $at),
                    heartbeat_at = $at,
                    worker = $worker
                WHERE id = $id AND status = $queued
                """;
            command.Parameters.AddWithValue("$running", JobStatus.Running.ToWireValue());
            command.Parameters.AddWithValue("$at", Now());
            command.Parameters.AddWithValue("$worker", worker ?? "");
            command.Parameters.AddWithValue("$id", jobId);
            command.Parameters.AddWithValue("$queued", JobStatus.Queued.ToWireValue());
            var changed = command.ExecuteNonQuery();
            return ValueTask.FromResult(changed > 0 ? GetLocked(connection, jobId) : null);
        }
    }

    /// <inheritdoc />
    public ValueTask HeartbeatAsync(string jobId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(jobId);
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = "UPDATE knowledge_jobs SET heartbeat_at = $at WHERE id = $id";
            command.Parameters.AddWithValue("$at", Now());
            command.Parameters.AddWithValue("$id", jobId);
            command.ExecuteNonQuery();
        }
        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public ValueTask FinishAsync(string jobId, IngestReport report, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(jobId);
        ArgumentNullException.ThrowIfNull(report);
        cancellationToken.ThrowIfCancellationRequested();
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
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE knowledge_jobs
                SET status = $status, finished_at = $at, stats = $stats
                WHERE id = $id
                """;
            command.Parameters.AddWithValue("$status", report.Status.ToString().ToLowerInvariant());
            command.Parameters.AddWithValue("$at", Now());
            command.Parameters.AddWithValue("$stats", JsonSerializer.Serialize(stats, JsonDefaults.Options));
            command.Parameters.AddWithValue("$id", jobId);
            command.ExecuteNonQuery();
        }
        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public ValueTask FailAsync(string jobId, string error, string kind, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(jobId);
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE knowledge_jobs
                SET status = $status, finished_at = $at, error = $error, error_kind = $kind
                WHERE id = $id
                """;
            command.Parameters.AddWithValue("$status", JobStatus.Failed.ToWireValue());
            command.Parameters.AddWithValue("$at", Now());
            command.Parameters.AddWithValue("$error", error);
            command.Parameters.AddWithValue("$kind", kind);
            command.Parameters.AddWithValue("$id", jobId);
            command.ExecuteNonQuery();
        }
        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public ValueTask CancelAsync(string jobId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(jobId);
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = "UPDATE knowledge_jobs SET cancel_requested = 1 WHERE id = $id";
            command.Parameters.AddWithValue("$id", jobId);
            command.ExecuteNonQuery();
        }
        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public ValueTask CancelledAsync(string jobId, string reason = "cancelled", CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(jobId);
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE knowledge_jobs
                SET status = $status, finished_at = $at, error = $error, cancel_requested = 1
                WHERE id = $id
                """;
            command.Parameters.AddWithValue("$status", JobStatus.Cancelled.ToWireValue());
            command.Parameters.AddWithValue("$at", Now());
            command.Parameters.AddWithValue("$error", reason);
            command.Parameters.AddWithValue("$id", jobId);
            command.ExecuteNonQuery();
        }
        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public ValueTask<JobRecord?> GetAsync(string jobId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(jobId);
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            using var connection = Open();
            return ValueTask.FromResult(GetLocked(connection, jobId));
        }
    }

    /// <inheritdoc />
    public ValueTask<JobRecord?> ActiveAsync(string sourceId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceId);
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"SELECT {Columns} FROM knowledge_jobs WHERE source_id = $source AND status IN ('queued', 'running') ORDER BY enqueued_at DESC LIMIT 1";
            command.Parameters.AddWithValue("$source", sourceId);
            using var reader = command.ExecuteReader();
            return ValueTask.FromResult(reader.Read() ? ReadRecord(reader) : null);
        }
    }

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<JobRecord>> ListAsync(string? sourceId = null, string? status = null, int limit = 50, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var clauses = new List<string>();
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            if (!string.IsNullOrWhiteSpace(sourceId))
            {
                clauses.Add("source_id = $source");
                command.Parameters.AddWithValue("$source", sourceId);
            }
            if (!string.IsNullOrWhiteSpace(status))
            {
                clauses.Add("status = $status");
                command.Parameters.AddWithValue("$status", status.ToLowerInvariant());
            }
            var where = clauses.Count == 0 ? "" : " WHERE " + string.Join(" AND ", clauses);
            command.CommandText = $"SELECT {Columns} FROM knowledge_jobs{where} ORDER BY enqueued_at DESC LIMIT $limit";
            command.Parameters.AddWithValue("$limit", Math.Max(1, limit));
            using var reader = command.ExecuteReader();
            var items = new List<JobRecord>();
            while (reader.Read())
            {
                items.Add(ReadRecord(reader));
            }
            return ValueTask.FromResult<IReadOnlyList<JobRecord>>(items);
        }
    }

    private const string Columns =
        "id, source_id, status, attempt, enqueued_at, started_at, finished_at, heartbeat_at, worker, cancel_requested, error, error_kind, stats";

    private JobRecord? GetLocked(SqliteConnection connection, string jobId)
    {
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT {Columns} FROM knowledge_jobs WHERE id = $id";
        command.Parameters.AddWithValue("$id", jobId);
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadRecord(reader) : null;
    }

    private static JobRecord ReadRecord(SqliteDataReader reader)
    {
        var stats = new Dictionary<string, object?>(StringComparer.Ordinal);
        try
        {
            var raw = reader.GetString(12);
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
            EnqueuedAt = ParseTime(reader.IsDBNull(4) ? null : reader.GetString(4)),
            StartedAt = ParseTime(reader.IsDBNull(5) ? null : reader.GetString(5)),
            FinishedAt = ParseTime(reader.IsDBNull(6) ? null : reader.GetString(6)),
            HeartbeatAt = ParseTime(reader.IsDBNull(7) ? null : reader.GetString(7)),
            Worker = reader.IsDBNull(8) ? "" : reader.GetString(8),
            CancelRequested = !reader.IsDBNull(9) && reader.GetInt64(9) != 0,
            Error = reader.IsDBNull(10) ? null : reader.GetString(10),
            ErrorKind = reader.IsDBNull(11) ? null : reader.GetString(11),
            Stats = stats,
        };
    }

    private static DateTimeOffset? ParseTime(string? value) =>
        DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed)
            ? parsed
            : null;

    private static string Now() => DateTimeOffset.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'", CultureInfo.InvariantCulture);

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection($"Data Source={_path};Default Timeout=10");
        connection.Open();
        using var pragma = connection.CreateCommand();
        pragma.CommandText = "PRAGMA journal_mode=WAL;";
        pragma.ExecuteNonQuery();
        return connection;
    }
}
