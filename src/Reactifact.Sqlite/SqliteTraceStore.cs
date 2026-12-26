using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Reactifact.Internal;

namespace Reactifact.Sqlite;

/// <summary>
/// SQLite-backed run trace store preserving save order and durable reviewer
/// tags/annotations (<c>reactifact_tags</c>, <c>reactifact_run_tags</c>).
/// </summary>
public sealed class SqliteTraceStore :
    IAsyncTraceStore,
    ITraceQueryStore,
    IAsyncTraceQueryStore,
    ITraceReviewStore,
    IAsyncTraceReviewStore,
    IAsyncTraceDeletionStore
{
    private readonly string _connectionString;
    private readonly int? _maxTraces;

    /// <summary>Opens (or creates) a SQLite database file for run traces.</summary>
    /// <param name="databasePath">Path to the SQLite database file.</param>
    /// <param name="maxTraces">Optional retention cap: oldest traces beyond this count are deleted on save.</param>
    public SqliteTraceStore(string databasePath, int? maxTraces = null)
    {
        if (maxTraces is < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(maxTraces), "maxTraces must be positive or null");
        }
        _maxTraces = maxTraces;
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

    /// <summary>Configured retention cap, when any.</summary>
    public int? MaxTraces => _maxTraces;

    /// <inheritdoc />
    public void Save(RunTrace trace)
    {
        ArgumentNullException.ThrowIfNull(trace);
        ArgumentException.ThrowIfNullOrWhiteSpace(trace.Id);
        var json = JsonSerializer.Serialize(trace, JsonDefaults.Options);
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO reactifact_traces (trace_id, json)
                VALUES ($id, $json)
                ON CONFLICT(trace_id) DO UPDATE SET json = excluded.json;
                """;
            command.Parameters.AddWithValue("$id", trace.Id);
            command.Parameters.AddWithValue("$json", json);
            command.ExecuteNonQuery();
        }
        if (_maxTraces is { } max)
        {
            using var prune = connection.CreateCommand();
            prune.Transaction = transaction;
            prune.CommandText = """
                DELETE FROM reactifact_traces
                WHERE trace_id IN (
                    SELECT trace_id FROM reactifact_traces ORDER BY seq DESC LIMIT -1 OFFSET $max
                );
                """;
            prune.Parameters.AddWithValue("$max", max);
            prune.ExecuteNonQuery();
        }
        transaction.Commit();
    }

    /// <inheritdoc />
    /// <remarks>Microsoft.Data.Sqlite has no asynchronous I/O; the work completes synchronously.</remarks>
    public ValueTask SaveAsync(RunTrace trace, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Save(trace);
        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public ValueTask<RunTrace?> LatestAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(Latest());
    }

    /// <inheritdoc />
    public ValueTask<RunTrace?> GetAsync(string id, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(Get(id));
    }

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<RunTrace>> ListAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(List());
    }

    /// <inheritdoc />
    public ValueTask ClearAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Clear();
        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public ValueTask<TracePage> QueryAsync(TraceQuery query, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(Query(query));
    }

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<TraceTag>> ListTagsAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(ListTags());
    }

    /// <inheritdoc />
    public ValueTask<int> TagRunsAsync(
        IReadOnlyList<string> runIds,
        string tag,
        string note = "",
        string color = "",
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(TagRuns(runIds, tag, note, color));
    }

    /// <inheritdoc />
    public ValueTask<int> UntagRunsAsync(
        IReadOnlyList<string> runIds,
        string tag,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(UntagRuns(runIds, tag));
    }

    /// <inheritdoc />
    public ValueTask SetTagColorAsync(
        string name,
        string color,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        SetTagColor(name, color);
        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public ValueTask RenameTagAsync(
        string oldName,
        string newName,
        string? color = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        RenameTag(oldName, newName, color);
        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public ValueTask DeleteTagAsync(string name, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        DeleteTag(name);
        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<TraceTagAssignment>> AnnotationsAsync(
        string traceId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(Annotations(traceId));
    }

    /// <inheritdoc />
    public ValueTask<bool> DeleteAsync(string id, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        using (var tags = connection.CreateCommand())
        {
            tags.Transaction = transaction;
            tags.CommandText = "DELETE FROM reactifact_run_tags WHERE trace_id = $id;";
            tags.Parameters.AddWithValue("$id", id);
            tags.ExecuteNonQuery();
        }
        int removed;
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = "DELETE FROM reactifact_traces WHERE trace_id = $id;";
            command.Parameters.AddWithValue("$id", id);
            removed = command.ExecuteNonQuery();
        }
        transaction.Commit();
        return ValueTask.FromResult(removed > 0);
    }

    /// <inheritdoc />
    public TracePage Query(TraceQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        var limit = Math.Max(0, query.Limit);
        var offset = Math.Max(0, query.Offset);
        using var connection = Open();
        using var command = connection.CreateCommand();
        var where = new List<string> { "1=1" };
        void Add(string clause, string name, object? value)
        {
            if (value is null)
            {
                return;
            }
            where.Add(clause);
            command.Parameters.AddWithValue(name, value);
        }
        Add("json_extract(json, '$.sessionId') = $session", "$session",
            string.IsNullOrEmpty(query.SessionId) ? null : query.SessionId);
        if (!string.IsNullOrEmpty(query.OwnerId))
        {
            if (query.IncludeUnowned)
            {
                where.Add("(json_extract(json, '$.ownerId') = $owner OR json_extract(json, '$.ownerId') IS NULL OR json_extract(json, '$.ownerId') = '')");
            }
            else
            {
                where.Add("json_extract(json, '$.ownerId') = $owner");
            }
            command.Parameters.AddWithValue("$owner", query.OwnerId);
        }
        Add("LOWER(json_extract(json, '$.outcome')) = LOWER($outcome)", "$outcome",
            string.IsNullOrEmpty(query.Outcome) ? null : query.Outcome);
        Add("json_extract(json, '$.scope') = $scope", "$scope",
            string.IsNullOrEmpty(query.Scope) ? null : query.Scope);
        Add("json_extract(json, '$.branch') = $branch", "$branch",
            string.IsNullOrEmpty(query.Branch) ? null : query.Branch);
        Add("json_extract(json, '$.parentRunId') = $parent", "$parent",
            string.IsNullOrEmpty(query.ParentRunId) ? null : query.ParentRunId);
        if (query.HasErrors is { } hasErrors)
        {
            where.Add(hasErrors
                ? "CAST(json_extract(json, '$.errors') AS INTEGER) > 0"
                : "COALESCE(CAST(json_extract(json, '$.errors') AS INTEGER), 0) = 0");
        }
        Add("json LIKE '%' || $search || '%'", "$search",
            string.IsNullOrEmpty(query.Search) ? null : query.Search);
        var whereSql = string.Join(" AND ", where);
        using (var count = connection.CreateCommand())
        {
            count.CommandText = $"SELECT COUNT(*) FROM reactifact_traces WHERE {whereSql};";
            foreach (System.Data.IDataParameter parameter in command.Parameters)
            {
                count.Parameters.AddWithValue(parameter.ParameterName, parameter.Value);
            }
            var total = Convert.ToInt32(count.ExecuteScalar());
            command.CommandText = $"""
                SELECT json FROM reactifact_traces
                WHERE {whereSql}
                ORDER BY seq {(query.NewestFirst ? "DESC" : "ASC")}
                LIMIT $limit OFFSET $offset;
                """;
            command.Parameters.AddWithValue("$limit", limit);
            command.Parameters.AddWithValue("$offset", offset);
            using var reader = command.ExecuteReader();
            var traces = new List<RunTrace>();
            while (reader.Read())
            {
                traces.Add(Deserialize(reader.GetString(0)));
            }
            return new TracePage(traces, total);
        }
    }

    /// <inheritdoc />
    public RunTrace? Latest()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT json FROM reactifact_traces ORDER BY seq DESC LIMIT 1;";
        return command.ExecuteScalar() is string json ? Deserialize(json) : null;
    }

    /// <inheritdoc />
    public RunTrace? Get(string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT json FROM reactifact_traces WHERE trace_id = $id;";
        command.Parameters.AddWithValue("$id", id);
        return command.ExecuteScalar() is string json ? Deserialize(json) : null;
    }

    /// <inheritdoc />
    public IReadOnlyList<RunTrace> List()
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

    /// <inheritdoc />
    public void Clear()
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        foreach (var statement in new[]
                 {
                     "DELETE FROM reactifact_run_tags;",
                     "DELETE FROM reactifact_tags;",
                     "DELETE FROM reactifact_traces;",
                 })
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = statement;
            command.ExecuteNonQuery();
        }
        transaction.Commit();
    }

    /// <inheritdoc />
    public IReadOnlyList<TraceTag> ListTags()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT t.name, t.color, COUNT(rt.trace_id), t.created_at
            FROM reactifact_tags t
            LEFT JOIN reactifact_run_tags rt ON rt.tag = t.name
            GROUP BY t.name, t.color, t.created_at
            ORDER BY t.name;
            """;
        using var reader = command.ExecuteReader();
        var items = new List<TraceTag>();
        while (reader.Read())
        {
            items.Add(new TraceTag(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetInt32(2),
                ReadTime(reader, 3)));
        }
        return items;
    }

    /// <inheritdoc />
    public int TagRuns(IReadOnlyList<string> runIds, string tag, string note = "", string color = "")
    {
        ArgumentNullException.ThrowIfNull(runIds);
        ArgumentException.ThrowIfNullOrWhiteSpace(tag);
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        var matched = ExistingIds(connection, transaction, runIds);
        if (matched.Count == 0)
        {
            return 0;
        }
        var now = DateTimeOffset.UtcNow;
        using (var upsertTag = connection.CreateCommand())
        {
            upsertTag.Transaction = transaction;
            upsertTag.CommandText = """
                INSERT INTO reactifact_tags (name, color, created_at)
                VALUES ($name, $color, $now)
                ON CONFLICT(name) DO UPDATE SET
                    color = CASE WHEN excluded.color <> '' THEN excluded.color ELSE reactifact_tags.color END;
                """;
            upsertTag.Parameters.AddWithValue("name", tag);
            upsertTag.Parameters.AddWithValue("$color", color ?? "");
            upsertTag.Parameters.AddWithValue("$now", now.ToString("O", CultureInfo.InvariantCulture));
            upsertTag.ExecuteNonQuery();
        }
        foreach (var id in matched)
        {
            using var insert = connection.CreateCommand();
            insert.Transaction = transaction;
            insert.CommandText = """
                INSERT INTO reactifact_run_tags (trace_id, tag, note, created_at, updated_at)
                VALUES ($id, $tag, $note, $now, $now)
                ON CONFLICT(trace_id, tag) DO UPDATE SET
                    note = excluded.note,
                    updated_at = excluded.updated_at;
                """;
            insert.Parameters.AddWithValue("$id", id);
            insert.Parameters.AddWithValue("$tag", tag);
            insert.Parameters.AddWithValue("$note", note ?? "");
            insert.Parameters.AddWithValue("$now", now.ToString("O", CultureInfo.InvariantCulture));
            insert.ExecuteNonQuery();
        }
        transaction.Commit();
        return matched.Count;
    }

    /// <inheritdoc />
    public int UntagRuns(IReadOnlyList<string> runIds, string tag)
    {
        ArgumentNullException.ThrowIfNull(runIds);
        ArgumentException.ThrowIfNullOrWhiteSpace(tag);
        if (runIds.Count == 0)
        {
            return 0;
        }
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        var removed = 0;
        foreach (var id in runIds.Distinct(StringComparer.Ordinal))
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "DELETE FROM reactifact_run_tags WHERE trace_id = $id AND tag = $tag;";
            command.Parameters.AddWithValue("$id", id);
            command.Parameters.AddWithValue("$tag", tag);
            removed += command.ExecuteNonQuery();
        }
        transaction.Commit();
        return removed;
    }

    /// <inheritdoc />
    public void SetTagColor(string name, string color)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO reactifact_tags (name, color, created_at)
            VALUES ($name, $color, $now)
            ON CONFLICT(name) DO UPDATE SET color = excluded.color;
            """;
        command.Parameters.AddWithValue("$name", name);
        command.Parameters.AddWithValue("$color", color ?? "");
        command.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
        command.ExecuteNonQuery();
    }

    /// <inheritdoc />
    public void RenameTag(string oldName, string newName, string? color = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(oldName);
        ArgumentException.ThrowIfNullOrWhiteSpace(newName);
        if (string.Equals(oldName, newName, StringComparison.Ordinal))
        {
            if (color is not null)
            {
                SetTagColor(oldName, color);
            }
            return;
        }
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        var now = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture);
        using (var tags = connection.CreateCommand())
        {
            tags.Transaction = transaction;
            tags.CommandText = """
                INSERT INTO reactifact_tags (name, color, created_at)
                SELECT $new, $color, $now
                WHERE NOT EXISTS (SELECT 1 FROM reactifact_tags WHERE name = $new);
                """;
            tags.Parameters.AddWithValue("$new", newName);
            tags.Parameters.AddWithValue("$color", color ?? "");
            tags.Parameters.AddWithValue("$now", now);
            tags.ExecuteNonQuery();
        }
        if (color is not null)
        {
            using var setColor = connection.CreateCommand();
            setColor.Transaction = transaction;
            setColor.CommandText = "UPDATE reactifact_tags SET color = $color WHERE name = $new;";
            setColor.Parameters.AddWithValue("$color", color);
            setColor.Parameters.AddWithValue("$new", newName);
            setColor.ExecuteNonQuery();
        }
        using (var move = connection.CreateCommand())
        {
            move.Transaction = transaction;
            move.CommandText = """
                UPDATE OR REPLACE reactifact_run_tags
                SET tag = $new, updated_at = $now
                WHERE tag = $old;
                """;
            move.Parameters.AddWithValue("$new", newName);
            move.Parameters.AddWithValue("$old", oldName);
            move.Parameters.AddWithValue("$now", now);
            move.ExecuteNonQuery();
        }
        using (var remove = connection.CreateCommand())
        {
            remove.Transaction = transaction;
            remove.CommandText = "DELETE FROM reactifact_tags WHERE name = $old;";
            remove.Parameters.AddWithValue("$old", oldName);
            remove.ExecuteNonQuery();
        }
        transaction.Commit();
    }

    /// <inheritdoc />
    public void DeleteTag(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        using (var assignments = connection.CreateCommand())
        {
            assignments.Transaction = transaction;
            assignments.CommandText = "DELETE FROM reactifact_run_tags WHERE tag = $name;";
            assignments.Parameters.AddWithValue("$name", name);
            assignments.ExecuteNonQuery();
        }
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "DELETE FROM reactifact_tags WHERE name = $name;";
        command.Parameters.AddWithValue("$name", name);
        command.ExecuteNonQuery();
        transaction.Commit();
    }

    /// <inheritdoc />
    public IReadOnlyList<TraceTagAssignment> Annotations(string traceId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(traceId);
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT rt.tag, rt.note, COALESCE(t.color, ''), rt.created_at, rt.updated_at
            FROM reactifact_run_tags rt
            LEFT JOIN reactifact_tags t ON t.name = rt.tag
            WHERE rt.trace_id = $id
            ORDER BY rt.tag;
            """;
        command.Parameters.AddWithValue("$id", traceId);
        using var reader = command.ExecuteReader();
        var items = new List<TraceTagAssignment>();
        while (reader.Read())
        {
            items.Add(new TraceTagAssignment(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetString(2),
                ReadTime(reader, 3),
                ReadTime(reader, 4)));
        }
        return items;
    }

    private static List<string> ExistingIds(SqliteConnection connection, SqliteTransaction transaction, IReadOnlyList<string> ids)
    {
        var existing = new HashSet<string>(StringComparer.Ordinal);
        using (var select = connection.CreateCommand())
        {
            select.Transaction = transaction;
            select.CommandText = "SELECT trace_id FROM reactifact_traces;";
            using var reader = select.ExecuteReader();
            while (reader.Read())
            {
                existing.Add(reader.GetString(0));
            }
        }
        return ids.Distinct(StringComparer.Ordinal).Where(existing.Contains).ToList();
    }

    private static DateTimeOffset? ReadTime(SqliteDataReader reader, int ordinal)
    {
        if (reader.IsDBNull(ordinal))
        {
            return null;
        }
        return DateTimeOffset.TryParse(reader.GetString(ordinal), CultureInfo.InvariantCulture,
            DateTimeStyles.RoundtripKind, out var parsed)
            ? parsed
            : null;
    }

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        using var busy = connection.CreateCommand();
        busy.CommandText = "PRAGMA busy_timeout = 5000;";
        busy.ExecuteNonQuery();
        return connection;
    }

    private const string MigrationComponent = "traces";

    private static readonly SqliteMigration[] SchemaMigrations =
    [
        new(1, "traces, tags and annotations baseline",
            (connection, transaction) => SqliteSchemaMigrations.Execute(connection, transaction, """
                CREATE TABLE IF NOT EXISTS reactifact_traces (
                    seq INTEGER PRIMARY KEY AUTOINCREMENT,
                    trace_id TEXT NOT NULL UNIQUE,
                    json TEXT NOT NULL
                );
                CREATE TABLE IF NOT EXISTS reactifact_tags (
                    name TEXT PRIMARY KEY,
                    color TEXT NOT NULL DEFAULT '',
                    created_at TEXT NOT NULL
                );
                CREATE TABLE IF NOT EXISTS reactifact_run_tags (
                    trace_id TEXT NOT NULL,
                    tag TEXT NOT NULL,
                    note TEXT NOT NULL DEFAULT '',
                    created_at TEXT NOT NULL,
                    updated_at TEXT NOT NULL,
                    PRIMARY KEY (trace_id, tag)
                );
                CREATE INDEX IF NOT EXISTS reactifact_run_tags_tag ON reactifact_run_tags(tag);
                """)),
    ];

    private void EnsureSchema()
    {
        using var connection = Open();
        using (var wal = connection.CreateCommand())
        {
            // WAL lets dashboard readers proceed without blocking the single trace writer.
            wal.CommandText = "PRAGMA journal_mode=WAL;";
            wal.ExecuteNonQuery();
        }
        SqliteSchemaMigrations.Apply(connection, MigrationComponent, SchemaMigrations);
    }

    private static RunTrace Deserialize(string json) =>
        JsonSerializer.Deserialize<RunTrace>(json, JsonDefaults.Options)
        ?? throw new InvalidOperationException("stored trace JSON is null");
}
