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
public sealed class PostgresTraceStore : ITraceQueryStore, ITraceReviewStore
{
    private const string Table = "reactifact_traces";
    private const string TagTable = "reactifact_tags";
    private const string RunTagTable = "reactifact_run_tags";
    private readonly object _gate = new();
    private readonly string _connectionString;
    private readonly string? _schema;
    private readonly int? _maxTraces;
    private bool _schemaReady;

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
    public void Save(RunTrace trace)
    {
        ArgumentNullException.ThrowIfNull(trace);
        ArgumentException.ThrowIfNullOrWhiteSpace(trace.Id);
        var json = JsonSerializer.Serialize(trace, JsonDefaults.Options);
        lock (_gate)
        {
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
    }

    /// <inheritdoc />
    public TracePage Query(TraceQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        var limit = Math.Max(0, query.Limit);
        var offset = Math.Max(0, query.Offset);
        lock (_gate)
        {
            EnsureSchema();
            using var connection = Open();
            using var command = connection.CreateCommand();
            var where = new List<string> { "1=1" };
            if (!string.IsNullOrEmpty(query.SessionId))
            {
                where.Add("json->>'sessionId' = @session");
                command.Parameters.AddWithValue("session", query.SessionId);
            }
            if (!string.IsNullOrEmpty(query.OwnerId))
            {
                where.Add(query.IncludeUnowned
                    ? "(json->>'ownerId' = @owner OR json->>'ownerId' IS NULL OR json->>'ownerId' = '')"
                    : "json->>'ownerId' = @owner");
                command.Parameters.AddWithValue("owner", query.OwnerId);
            }
            if (!string.IsNullOrEmpty(query.Outcome))
            {
                where.Add("LOWER(json->>'outcome') = LOWER(@outcome)");
                command.Parameters.AddWithValue("outcome", query.Outcome);
            }
            if (!string.IsNullOrEmpty(query.Scope))
            {
                where.Add("json->>'scope' = @scope");
                command.Parameters.AddWithValue("scope", query.Scope);
            }
            if (!string.IsNullOrEmpty(query.Branch))
            {
                where.Add("json->>'branch' = @branch");
                command.Parameters.AddWithValue("branch", query.Branch);
            }
            if (!string.IsNullOrEmpty(query.ParentRunId))
            {
                where.Add("json->>'parentRunId' = @parent");
                command.Parameters.AddWithValue("parent", query.ParentRunId);
            }
            if (query.HasErrors is { } hasErrors)
            {
                where.Add(hasErrors
                    ? "COALESCE((json->>'errors')::int, 0) > 0"
                    : "COALESCE((json->>'errors')::int, 0) = 0");
            }
            if (!string.IsNullOrEmpty(query.Search))
            {
                where.Add("json::text ILIKE '%' || @search || '%'");
                command.Parameters.AddWithValue("search", query.Search);
            }
            var whereSql = string.Join(" AND ", where);
            using (var count = connection.CreateCommand())
            {
                count.CommandText = $"SELECT COUNT(*) FROM {TableName()} WHERE {whereSql};";
                foreach (NpgsqlParameter parameter in command.Parameters)
                {
                    count.Parameters.AddWithValue(parameter.ParameterName, parameter.Value ?? DBNull.Value);
                }
                var total = Convert.ToInt32(count.ExecuteScalar());
                command.CommandText = $"""
                    SELECT json::text FROM {TableName()}
                    WHERE {whereSql}
                    ORDER BY seq {(query.NewestFirst ? "DESC" : "ASC")}
                    LIMIT @limit OFFSET @offset;
                    """;
                command.Parameters.AddWithValue("limit", limit);
                command.Parameters.AddWithValue("offset", offset);
                using var reader = command.ExecuteReader();
                var traces = new List<RunTrace>();
                while (reader.Read())
                {
                    traces.Add(Deserialize(reader.GetString(0)));
                }
                return new TracePage(traces, total);
            }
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

    /// <inheritdoc />
    public IReadOnlyList<TraceTag> ListTags()
    {
        lock (_gate)
        {
            EnsureSchema();
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                SELECT t.name, t.color, COUNT(rt.trace_id), t.created_at
                FROM {TagTableName()} t
                LEFT JOIN {RunTagTableName()} rt ON rt.tag = t.name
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
    }

    /// <inheritdoc />
    public int TagRuns(IReadOnlyList<string> runIds, string tag, string note = "", string color = "")
    {
        ArgumentNullException.ThrowIfNull(runIds);
        ArgumentException.ThrowIfNullOrWhiteSpace(tag);
        lock (_gate)
        {
            EnsureSchema();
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
                upsertTag.CommandText = $"""
                    INSERT INTO {TagTableName()} (name, color, created_at)
                    VALUES (@name, @color, @now)
                    ON CONFLICT (name) DO UPDATE SET
                        color = CASE WHEN EXCLUDED.color <> '' THEN EXCLUDED.color ELSE {TagTableName()}.color END;
                    """;
                upsertTag.Parameters.AddWithValue("name", tag);
                upsertTag.Parameters.AddWithValue("color", color ?? "");
                upsertTag.Parameters.AddWithValue("now", now);
                upsertTag.ExecuteNonQuery();
            }
            foreach (var id in matched)
            {
                using var insert = connection.CreateCommand();
                insert.Transaction = transaction;
                insert.CommandText = $"""
                    INSERT INTO {RunTagTableName()} (trace_id, tag, note, created_at, updated_at)
                    VALUES (@id, @tag, @note, @now, @now)
                    ON CONFLICT (trace_id, tag) DO UPDATE SET
                        note = EXCLUDED.note,
                        updated_at = EXCLUDED.updated_at;
                    """;
                insert.Parameters.AddWithValue("id", id);
                insert.Parameters.AddWithValue("tag", tag);
                insert.Parameters.AddWithValue("note", note ?? "");
                insert.Parameters.AddWithValue("now", now);
                insert.ExecuteNonQuery();
            }
            transaction.Commit();
            return matched.Count;
        }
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
        lock (_gate)
        {
            EnsureSchema();
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                DELETE FROM {RunTagTableName()}
                WHERE tag = @tag AND trace_id = ANY(@ids);
                """;
            command.Parameters.AddWithValue("tag", tag);
            command.Parameters.Add(new NpgsqlParameter("ids", NpgsqlDbType.Array | NpgsqlDbType.Text)
            {
                Value = runIds.Distinct(StringComparer.Ordinal).ToArray(),
            });
            return command.ExecuteNonQuery();
        }
    }

    /// <inheritdoc />
    public void SetTagColor(string name, string color)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        lock (_gate)
        {
            EnsureSchema();
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                INSERT INTO {TagTableName()} (name, color, created_at)
                VALUES (@name, @color, @now)
                ON CONFLICT (name) DO UPDATE SET color = EXCLUDED.color;
                """;
            command.Parameters.AddWithValue("name", name);
            command.Parameters.AddWithValue("color", color ?? "");
            command.Parameters.AddWithValue("now", DateTimeOffset.UtcNow);
            command.ExecuteNonQuery();
        }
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
        lock (_gate)
        {
            EnsureSchema();
            using var connection = Open();
            using var transaction = connection.BeginTransaction();
            using (var tags = connection.CreateCommand())
            {
                tags.Transaction = transaction;
                tags.CommandText = $"""
                    INSERT INTO {TagTableName()} (name, color, created_at)
                    VALUES (@new, @color, @now)
                    ON CONFLICT (name) DO UPDATE SET color = EXCLUDED.color;
                    """;
                tags.Parameters.AddWithValue("new", newName);
                tags.Parameters.AddWithValue("color", color ?? "");
                tags.Parameters.AddWithValue("now", DateTimeOffset.UtcNow);
                tags.ExecuteNonQuery();
            }
            using (var update = connection.CreateCommand())
            {
                update.Transaction = transaction;
                update.CommandText = $"""
                    UPDATE {RunTagTableName()}
                    SET tag = @new
                    WHERE tag = @old;
                    """;
                update.Parameters.AddWithValue("old", oldName);
                update.Parameters.AddWithValue("new", newName);
                update.ExecuteNonQuery();
            }
            using (var delete = connection.CreateCommand())
            {
                delete.Transaction = transaction;
                delete.CommandText = $"DELETE FROM {TagTableName()} WHERE name = @old;";
                delete.Parameters.AddWithValue("old", oldName);
                delete.ExecuteNonQuery();
            }
            transaction.Commit();
        }
    }

    /// <inheritdoc />
    public void DeleteTag(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        lock (_gate)
        {
            EnsureSchema();
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"DELETE FROM {TagTableName()} WHERE name = @name;";
            command.Parameters.AddWithValue("name", name);
            command.ExecuteNonQuery();
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<TraceTagAssignment> Annotations(string traceId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(traceId);
        lock (_gate)
        {
            EnsureSchema();
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                SELECT rt.tag, rt.note, COALESCE(t.color, ''), rt.created_at, rt.updated_at
                FROM {RunTagTableName()} rt
                LEFT JOIN {TagTableName()} t ON t.name = rt.tag
                WHERE rt.trace_id = @id
                ORDER BY rt.tag;
                """;
            command.Parameters.AddWithValue("id", traceId);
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
    }

    private List<string> ExistingIds(NpgsqlConnection connection, NpgsqlTransaction transaction, IReadOnlyList<string> ids)
    {
        if (ids.Count == 0)
        {
            return [];
        }
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"SELECT trace_id FROM {TableName()} WHERE trace_id = ANY(@ids);";
        command.Parameters.Add(new NpgsqlParameter("ids", NpgsqlDbType.Array | NpgsqlDbType.Text)
        {
            Value = ids.Distinct(StringComparer.Ordinal).ToArray(),
        });
        using var reader = command.ExecuteReader();
        var result = new List<string>();
        while (reader.Read())
        {
            result.Add(reader.GetString(0));
        }
        return result;
    }

    private NpgsqlConnection Open()
    {
        var connection = new NpgsqlConnection(_connectionString);
        connection.Open();
        return connection;
    }

    private string TableName() => PostgresSchema.Qualified(_schema, Table);

    private string TagTableName() => PostgresSchema.Qualified(_schema, TagTable);

    private string RunTagTableName() => PostgresSchema.Qualified(_schema, RunTagTable);

    private void EnsureSchema()
    {
        if (_schemaReady)
        {
            return;
        }
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        PostgresSchema.Ensure(connection, transaction, _schema,
            [Table, TagTable, RunTagTable], [Table, TagTable, RunTagTable]);
        using (var traces = connection.CreateCommand())
        {
            traces.Transaction = transaction;
            traces.CommandText = $"""
                CREATE TABLE IF NOT EXISTS {TableName()} (
                    seq BIGSERIAL PRIMARY KEY,
                    trace_id TEXT NOT NULL UNIQUE,
                    json JSONB NOT NULL
                );
                """;
            traces.ExecuteNonQuery();
        }
        using (var tags = connection.CreateCommand())
        {
            tags.Transaction = transaction;
            tags.CommandText = $"""
                CREATE TABLE IF NOT EXISTS {TagTableName()} (
                    name TEXT PRIMARY KEY NOT NULL,
                    color TEXT NOT NULL DEFAULT '',
                    created_at TIMESTAMPTZ NOT NULL
                );
                """;
            tags.ExecuteNonQuery();
        }
        using (var runTags = connection.CreateCommand())
        {
            runTags.Transaction = transaction;
            runTags.CommandText = $"""
                CREATE TABLE IF NOT EXISTS {RunTagTableName()} (
                    trace_id TEXT NOT NULL REFERENCES {TableName()}(trace_id) ON DELETE CASCADE,
                    tag TEXT NOT NULL REFERENCES {TagTableName()}(name) ON UPDATE CASCADE ON DELETE CASCADE,
                    note TEXT NOT NULL DEFAULT '',
                    created_at TIMESTAMPTZ NOT NULL,
                    updated_at TIMESTAMPTZ NOT NULL,
                    PRIMARY KEY (trace_id, tag)
                );
                """;
            runTags.ExecuteNonQuery();
        }
        transaction.Commit();
        _schemaReady = true;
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
