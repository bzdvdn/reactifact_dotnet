using Npgsql;
using NpgsqlTypes;

namespace Reactifact.Postgres;

public sealed partial class PostgresTraceStore
{
    /// <inheritdoc />
    public async ValueTask<TracePage> QueryAsync(
        TraceQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var limit = Math.Max(0, query.Limit);
        var offset = Math.Max(0, query.Offset);
        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = new NpgsqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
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
        await using (var count = connection.CreateCommand())
        {
            count.CommandText = $"SELECT COUNT(*) FROM {TableName()} WHERE {whereSql};";
            foreach (NpgsqlParameter parameter in command.Parameters)
            {
                count.Parameters.AddWithValue(parameter.ParameterName, parameter.Value ?? DBNull.Value);
            }
            var total = Convert.ToInt32(
                await count.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false));
            command.CommandText = $"""
                SELECT json::text FROM {TableName()}
                WHERE {whereSql}
                ORDER BY seq {(query.NewestFirst ? "DESC" : "ASC")}
                LIMIT @limit OFFSET @offset;
                """;
            command.Parameters.AddWithValue("limit", limit);
            command.Parameters.AddWithValue("offset", offset);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            var traces = new List<RunTrace>();
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                traces.Add(Deserialize(reader.GetString(0)));
            }
            return new TracePage(traces, total);
        }
    }

    /// <inheritdoc />
    public async ValueTask<RunTrace?> LatestAsync(CancellationToken cancellationToken = default)
    {
        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = new NpgsqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            $"SELECT json::text FROM {TableName()} ORDER BY seq DESC LIMIT 1;", connection);
        var result = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return result is string json ? Deserialize(json) : null;
    }

    /// <inheritdoc />
    public async ValueTask<RunTrace?> GetAsync(string id, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = new NpgsqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            $"SELECT json::text FROM {TableName()} WHERE trace_id = @id;", connection);
        command.Parameters.AddWithValue("id", id);
        var result = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return result is string json ? Deserialize(json) : null;
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<RunTrace>> ListAsync(CancellationToken cancellationToken = default)
    {
        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = new NpgsqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            $"SELECT json::text FROM {TableName()} ORDER BY seq;", connection);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var traces = new List<RunTrace>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            traces.Add(Deserialize(reader.GetString(0)));
        }
        return traces;
    }

    /// <inheritdoc />
    public async ValueTask<bool> DeleteAsync(string id, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = new NpgsqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken)
            .ConfigureAwait(false);
        await using (var tags = new NpgsqlCommand(
            $"DELETE FROM {RunTagTableName()} WHERE trace_id = @id;", connection, transaction))
        {
            tags.Parameters.AddWithValue("id", id);
            await tags.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        int removed;
        await using (var command = new NpgsqlCommand(
            $"DELETE FROM {TableName()} WHERE trace_id = @id;", connection, transaction))
        {
            command.Parameters.AddWithValue("id", id);
            removed = await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return removed > 0;
    }

    /// <inheritdoc />
    public async ValueTask ClearAsync(CancellationToken cancellationToken = default)
    {
        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = new NpgsqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            $"DELETE FROM {TableName()};", connection);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}
