using Npgsql;
using NpgsqlTypes;

namespace Reactifact.Postgres;

public sealed partial class PostgresTraceStore
{
    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<TraceTag>> ListTagsAsync(
        CancellationToken cancellationToken = default)
    {
        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = new NpgsqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand($"""
            SELECT t.name, t.color, COUNT(rt.trace_id), t.created_at
            FROM {TagTableName()} t
            LEFT JOIN {RunTagTableName()} rt ON rt.tag = t.name
            GROUP BY t.name, t.color, t.created_at
            ORDER BY t.name;
            """, connection);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var items = new List<TraceTag>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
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
    public async ValueTask<int> TagRunsAsync(
        IReadOnlyList<string> runIds,
        string tag,
        string note = "",
        string color = "",
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(runIds);
        ArgumentException.ThrowIfNullOrWhiteSpace(tag);
        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = new NpgsqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken)
            .ConfigureAwait(false);
        var matched = await ExistingIdsAsync(connection, transaction, runIds, cancellationToken)
            .ConfigureAwait(false);
        if (matched.Count == 0)
        {
            return 0;
        }
        var now = DateTimeOffset.UtcNow;
        await using (var upsertTag = new NpgsqlCommand($"""
            INSERT INTO {TagTableName()} (name, color, created_at)
            VALUES (@name, @color, @now)
            ON CONFLICT (name) DO UPDATE SET
                color = CASE WHEN EXCLUDED.color <> '' THEN EXCLUDED.color ELSE {TagTableName()}.color END;
            """, connection, transaction))
        {
            upsertTag.Parameters.AddWithValue("name", tag);
            upsertTag.Parameters.AddWithValue("color", color ?? "");
            upsertTag.Parameters.AddWithValue("now", now);
            await upsertTag.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        foreach (var id in matched)
        {
            await using var insert = new NpgsqlCommand($"""
                INSERT INTO {RunTagTableName()} (trace_id, tag, note, created_at, updated_at)
                VALUES (@id, @tag, @note, @now, @now)
                ON CONFLICT (trace_id, tag) DO UPDATE SET
                    note = EXCLUDED.note,
                    updated_at = EXCLUDED.updated_at;
                """, connection, transaction);
            insert.Parameters.AddWithValue("id", id);
            insert.Parameters.AddWithValue("tag", tag);
            insert.Parameters.AddWithValue("note", note ?? "");
            insert.Parameters.AddWithValue("now", now);
            await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return matched.Count;
    }

    /// <inheritdoc />
    public async ValueTask<int> UntagRunsAsync(
        IReadOnlyList<string> runIds,
        string tag,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(runIds);
        ArgumentException.ThrowIfNullOrWhiteSpace(tag);
        if (runIds.Count == 0)
        {
            return 0;
        }
        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = new NpgsqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand($"""
            DELETE FROM {RunTagTableName()}
            WHERE tag = @tag AND trace_id = ANY(@ids);
            """, connection);
        command.Parameters.AddWithValue("tag", tag);
        command.Parameters.Add(new NpgsqlParameter("ids", NpgsqlDbType.Array | NpgsqlDbType.Text)
        {
            Value = runIds.Distinct(StringComparer.Ordinal).ToArray(),
        });
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask SetTagColorAsync(
        string name,
        string color,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = new NpgsqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand($"""
            INSERT INTO {TagTableName()} (name, color, created_at)
            VALUES (@name, @color, @now)
            ON CONFLICT (name) DO UPDATE SET color = EXCLUDED.color;
            """, connection);
        command.Parameters.AddWithValue("name", name);
        command.Parameters.AddWithValue("color", color ?? "");
        command.Parameters.AddWithValue("now", DateTimeOffset.UtcNow);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask RenameTagAsync(
        string oldName,
        string newName,
        string? color = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(oldName);
        ArgumentException.ThrowIfNullOrWhiteSpace(newName);
        if (string.Equals(oldName, newName, StringComparison.Ordinal))
        {
            if (color is not null)
            {
                await SetTagColorAsync(oldName, color, cancellationToken).ConfigureAwait(false);
            }
            return;
        }
        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = new NpgsqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken)
            .ConfigureAwait(false);
        await using (var tags = new NpgsqlCommand($"""
            INSERT INTO {TagTableName()} (name, color, created_at)
            VALUES (@new, @color, @now)
            ON CONFLICT (name) DO UPDATE SET color = EXCLUDED.color;
            """, connection, transaction))
        {
            tags.Parameters.AddWithValue("new", newName);
            tags.Parameters.AddWithValue("color", color ?? "");
            tags.Parameters.AddWithValue("now", DateTimeOffset.UtcNow);
            await tags.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        await using (var update = new NpgsqlCommand($"""
            UPDATE {RunTagTableName()}
            SET tag = @new
            WHERE tag = @old;
            """, connection, transaction))
        {
            update.Parameters.AddWithValue("old", oldName);
            update.Parameters.AddWithValue("new", newName);
            await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        await using (var delete = new NpgsqlCommand(
            $"DELETE FROM {TagTableName()} WHERE name = @old;", connection, transaction))
        {
            delete.Parameters.AddWithValue("old", oldName);
            await delete.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask DeleteTagAsync(string name, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = new NpgsqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            $"DELETE FROM {TagTableName()} WHERE name = @name;", connection);
        command.Parameters.AddWithValue("name", name);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<TraceTagAssignment>> AnnotationsAsync(
        string traceId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(traceId);
        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = new NpgsqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand($"""
            SELECT rt.tag, rt.note, COALESCE(t.color, ''), rt.created_at, rt.updated_at
            FROM {RunTagTableName()} rt
            LEFT JOIN {TagTableName()} t ON t.name = rt.tag
            WHERE rt.trace_id = @id
            ORDER BY rt.tag;
            """, connection);
        command.Parameters.AddWithValue("id", traceId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var items = new List<TraceTagAssignment>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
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

    private async ValueTask<List<string>> ExistingIdsAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        IReadOnlyList<string> ids,
        CancellationToken cancellationToken)
    {
        if (ids.Count == 0)
        {
            return [];
        }
        await using var command = new NpgsqlCommand(
            $"SELECT trace_id FROM {TableName()} WHERE trace_id = ANY(@ids);", connection, transaction);
        command.Parameters.Add(new NpgsqlParameter("ids", NpgsqlDbType.Array | NpgsqlDbType.Text)
        {
            Value = ids.Distinct(StringComparer.Ordinal).ToArray(),
        });
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var result = new List<string>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            result.Add(reader.GetString(0));
        }
        return result;
    }
}
