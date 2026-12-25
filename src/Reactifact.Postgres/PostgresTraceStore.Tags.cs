using System.Text.Json;
using Npgsql;
using NpgsqlTypes;

namespace Reactifact.Postgres;

public sealed partial class PostgresTraceStore
{
    /// <inheritdoc />
    public IReadOnlyList<TraceTag> ListTags()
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

    /// <inheritdoc />
    public int TagRuns(IReadOnlyList<string> runIds, string tag, string note = "", string color = "")
    {
        ArgumentNullException.ThrowIfNull(runIds);
        ArgumentException.ThrowIfNullOrWhiteSpace(tag);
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

    /// <inheritdoc />
    public int UntagRuns(IReadOnlyList<string> runIds, string tag)
    {
        ArgumentNullException.ThrowIfNull(runIds);
        ArgumentException.ThrowIfNullOrWhiteSpace(tag);
        if (runIds.Count == 0)
        {
            return 0;
        }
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

    /// <inheritdoc />
    public void SetTagColor(string name, string color)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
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

    /// <inheritdoc />
    public void DeleteTag(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        EnsureSchema();
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = $"DELETE FROM {TagTableName()} WHERE name = @name;";
        command.Parameters.AddWithValue("name", name);
        command.ExecuteNonQuery();
    }

    /// <inheritdoc />
    public IReadOnlyList<TraceTagAssignment> Annotations(string traceId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(traceId);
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

}
