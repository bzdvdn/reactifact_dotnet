using System.Text.Json;
using Npgsql;
using NpgsqlTypes;

namespace Reactifact.Postgres;

public sealed partial class PostgresTraceStore
{
    /// <inheritdoc />
    public TracePage Query(TraceQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        var limit = Math.Max(0, query.Limit);
        var offset = Math.Max(0, query.Offset);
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

    /// <inheritdoc />
    public RunTrace? Latest()
    {
        EnsureSchema();
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT json::text FROM {TableName()} ORDER BY seq DESC LIMIT 1;";
        return command.ExecuteScalar() is string json ? Deserialize(json) : null;
    }

    /// <inheritdoc />
    public RunTrace? Get(string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        EnsureSchema();
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT json::text FROM {TableName()} WHERE trace_id = @id;";
        command.Parameters.AddWithValue("id", id);
        return command.ExecuteScalar() is string json ? Deserialize(json) : null;
    }

    /// <inheritdoc />
    public IReadOnlyList<RunTrace> List()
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

    /// <inheritdoc />
    public void Clear()
    {
        EnsureSchema();
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = $"DELETE FROM {TableName()};";
        command.ExecuteNonQuery();
    }

}
