using Reactifact.Postgres;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Npgsql;
using Reactifact.Knowledge;

namespace Reactifact.Knowledge.Postgres;

/// <summary>PostgreSQL/pgvector vector and full-text index with server-side hybrid search.</summary>
public sealed partial class PgVectorIndex : IIndexer, IKeywordIndexer, IBatchIndexer, ICountableIndex
{
    private const int UpsertBatchSize = 500;
    private readonly SemaphoreSlim _schemaGate = new(1, 1);
    private readonly string _connectionString;
    private readonly string _table;
    private readonly string? _schema;
    private readonly string _textSearchConfig;
    private int _dimensions;
    private volatile bool _schemaReady;

    /// <summary>Creates a PostgreSQL/pgvector index.</summary>
    /// <param name="connectionString">Npgsql connection string.</param>
    /// <param name="table">Table name (simple identifier).</param>
    /// <param name="dimensions">Optional pinned embedding dimension.</param>
    /// <param name="textSearchConfig">PostgreSQL text-search configuration (default <c>simple</c>).</param>
    /// <param name="schema">Schema name (default <c>reactifact</c>); null keeps unqualified search_path tables.</param>
    public PgVectorIndex(
        string connectionString,
        string table = "reactifact_chunks",
        int? dimensions = null,
        string textSearchConfig = "simple",
        string? schema = PostgresSchema.DefaultSchema)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        if (dimensions is < 1)
        {
            throw new ConfigException("dimensions must be >= 1");
        }
        if (string.IsNullOrWhiteSpace(table) || !IdentifierPattern().IsMatch(table))
        {
            throw new ConfigException("pgvector table name must be a simple identifier");
        }
        if (string.IsNullOrWhiteSpace(textSearchConfig) || !IdentifierPattern().IsMatch(textSearchConfig))
        {
            throw new ConfigException("textSearchConfig must be a simple identifier");
        }
        _connectionString = connectionString;
        _table = table;
        _dimensions = dimensions ?? 0;
        _textSearchConfig = textSearchConfig;
        _schema = PostgresSchema.Validate(schema);
    }

    /// <summary>Configured table name.</summary>
    public string Table => _table;

    /// <summary>Configured PostgreSQL schema, or null for unqualified tables.</summary>
    public string? Schema => _schema;

    /// <summary>Configured embedding dimension, or null when inferred.</summary>
    public int? Dimensions => _dimensions == 0 ? null : _dimensions;

    /// <summary>Pipeline fingerprint for this table and connection string.</summary>
    public string Signature
    {
        get
        {
            var digest = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(_connectionString)))[..12];
            var qualified = _schema is null ? _table : $"{_schema}.{_table}";
            return $"pgvector:{qualified}:{digest}";
        }
    }

    /// <inheritdoc />
    public async ValueTask UpsertAsync(Chunk chunk, IReadOnlyList<float> vector, string sourceId, string artifactHash,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(chunk);
        await UpsertBatchAsync([(chunk, vector, artifactHash)], sourceId, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask UpsertBatchAsync(
        IReadOnlyList<(Chunk Chunk, IReadOnlyList<float> Vector, string ArtifactHash)> items,
        string sourceId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (items.Count == 0)
        {
            return;
        }
        var first = VectorMath.CheckDimensions(_dimensions == 0 ? null : _dimensions, items[0].Vector, "pgvector");
        await EnsureTableAsync(first, cancellationToken).ConfigureAwait(false);
        foreach (var item in items)
        {
            VectorMath.CheckDimensions(_dimensions, item.Vector, "pgvector");
        }
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        for (var start = 0; start < items.Count; start += UpsertBatchSize)
        {
            var batch = items.Skip(start).Take(UpsertBatchSize).ToArray();
            await using var command = connection.CreateCommand();
            var builder = new StringBuilder();
            builder.Append($"INSERT INTO {TableName()} (id, source_uri, text, source, artifact_hash, embedding, metadata) VALUES ");
            for (var index = 0; index < batch.Length; index++)
            {
                if (index > 0)
                {
                    builder.Append(',');
                }
                builder.Append($"(@id{index}, @uri{index}, @text{index}, @source, @hash{index}, @emb{index}::vector, @meta{index}::jsonb)");
                var (chunk, vector, artifactHash) = batch[index];
                command.Parameters.AddWithValue($"id{index}", PointIds.ChunkPointId(chunk).ToString());
                command.Parameters.AddWithValue($"uri{index}", chunk.SourceUri);
                command.Parameters.AddWithValue($"text{index}", chunk.Text);
                command.Parameters.AddWithValue($"hash{index}", artifactHash);
                command.Parameters.AddWithValue($"emb{index}", VectorLiteral(vector));
                command.Parameters.AddWithValue($"meta{index}", JsonSerializer.Serialize(chunk.Metadata, JsonDefaults.Options));
            }
            builder.Append("""
                 ON CONFLICT (id) DO UPDATE SET
                    source_uri = EXCLUDED.source_uri,
                    text = EXCLUDED.text,
                    source = EXCLUDED.source,
                    artifact_hash = EXCLUDED.artifact_hash,
                    embedding = EXCLUDED.embedding,
                    metadata = EXCLUDED.metadata;
                """);
            command.Parameters.AddWithValue("source", sourceId);
            command.CommandText = builder.ToString();
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public async ValueTask ReconcileAsync(string sourceId, IReadOnlyDictionary<string, string> current,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceId);
        ArgumentNullException.ThrowIfNull(current);
        var dimensions = await ResolveDimensionsAsync(cancellationToken).ConfigureAwait(false);
        if (dimensions is null)
        {
            return;
        }
        await EnsureTableAsync(dimensions.Value, cancellationToken).ConfigureAwait(false);
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var stale = new List<string>();
        await using (var select = connection.CreateCommand())
        {
            select.Transaction = transaction;
            select.CommandText = $"SELECT id, source_uri, artifact_hash FROM {TableName()} WHERE source = @source";
            select.Parameters.AddWithValue("source", sourceId);
            await using var reader = await select.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                var uri = reader.GetString(1);
                var hash = reader.GetString(2);
                if (!current.TryGetValue(uri, out var expected) || !string.Equals(expected, hash, StringComparison.Ordinal))
                {
                    stale.Add(reader.GetString(0));
                }
            }
        }
        foreach (var id in stale)
        {
            await using var delete = connection.CreateCommand();
            delete.Transaction = transaction;
            delete.CommandText = $"DELETE FROM {TableName()} WHERE id = @id";
            delete.Parameters.AddWithValue("id", id);
            await delete.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<SearchHit>> SearchAsync(IReadOnlyList<float> vector, IndexQuery? query = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(vector);
        query ??= new IndexQuery();
        var dimensions = await ResolveDimensionsAsync(cancellationToken).ConfigureAwait(false);
        if (dimensions is null)
        {
            return [];
        }
        VectorMath.CheckDimensions(dimensions, vector, "pgvector");
        await EnsureTableAsync(dimensions.Value, cancellationToken).ConfigureAwait(false);
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        var conditions = new List<string>();
        AddFilters(command, conditions, query);
        var where = conditions.Count == 0 ? "" : "WHERE " + string.Join(" AND ", conditions);
        command.CommandText = $"""
            SELECT text, source_uri, metadata::text, 1 - (embedding <=> @vector::vector) AS score
            FROM {TableName()} {where}
            ORDER BY embedding <=> @vector::vector
            LIMIT @topK;
            """;
        command.Parameters.AddWithValue("vector", VectorLiteral(vector));
        command.Parameters.AddWithValue("topK", Math.Max(0, query.TopK));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var hits = new List<SearchHit>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            hits.Add(ReadHit(reader));
        }
        return hits;
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<SearchHit>> KeywordSearchAsync(string text, IndexQuery? query = null,
        CancellationToken cancellationToken = default)
    {
        query ??= new IndexQuery();
        if (string.IsNullOrWhiteSpace(text))
        {
            return [];
        }
        var dimensions = await ResolveDimensionsAsync(cancellationToken).ConfigureAwait(false);
        if (dimensions is null)
        {
            return [];
        }
        await EnsureTableAsync(dimensions.Value, cancellationToken).ConfigureAwait(false);
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        var conditions = new List<string>
        {
            $"to_tsvector('{_textSearchConfig}', text) @@ plainto_tsquery('{_textSearchConfig}', @text)",
        };
        AddFilters(command, conditions, query);
        command.CommandText = $"""
            SELECT text, source_uri, metadata::text,
                   ts_rank(to_tsvector('{_textSearchConfig}', text), plainto_tsquery('{_textSearchConfig}', @text)) AS score
            FROM {TableName()}
            WHERE {string.Join(" AND ", conditions)}
            ORDER BY score DESC
            LIMIT @topK;
            """;
        command.Parameters.AddWithValue("text", text);
        command.Parameters.AddWithValue("topK", Math.Max(0, query.TopK));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var hits = new List<SearchHit>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            hits.Add(ReadHit(reader));
        }
        return hits;
    }

    /// <inheritdoc />
    public async ValueTask<int> CountAsync(CancellationToken cancellationToken = default)
    {
        var dimensions = await ResolveDimensionsAsync(cancellationToken).ConfigureAwait(false);
        if (dimensions is null)
        {
            return 0;
        }
        await EnsureTableAsync(dimensions.Value, cancellationToken).ConfigureAwait(false);
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT count(*) FROM {TableName()}";
        var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return value is null or DBNull ? 0 : Convert.ToInt32(value, CultureInfo.InvariantCulture);
    }

    private static void AddFilters(NpgsqlCommand command, List<string> conditions, IndexQuery query)
    {
        if (query.Filters is { Count: > 0 })
        {
            conditions.Add("metadata @> @filters::jsonb");
            command.Parameters.AddWithValue("filters", JsonSerializer.Serialize(query.Filters, JsonDefaults.Options));
        }
        if (query.SourceId is not null)
        {
            conditions.Add("source = @source");
            command.Parameters.AddWithValue("source", query.SourceId);
        }
        if (query.Principals is not null)
        {
            conditions.Add(
                "(NOT (metadata ? 'acl') OR jsonb_array_length(COALESCE(metadata->'acl', '[]'::jsonb)) = 0 OR metadata->'acl' ?| @principals::text[])");
            command.Parameters.AddWithValue("principals", query.Principals.ToArray());
        }
    }

    private static SearchHit ReadHit(NpgsqlDataReader reader)
    {
        var metadata = JsonSerializer.Deserialize<Dictionary<string, object?>>(reader.GetString(2), JsonDefaults.Options)
                       ?? new Dictionary<string, object?>();
        return new SearchHit
        {
            Text = reader.GetString(0),
            SourceUri = reader.GetString(1),
            Metadata = metadata,
            Score = reader.GetDouble(3),
        };
    }

    private async Task EnsureTableAsync(int dimensions, CancellationToken cancellationToken)
    {
        if (dimensions < 1)
        {
            throw new ConfigException("vector dimensions must be >= 1");
        }
        if (_dimensions != 0 && _dimensions != dimensions)
        {
            throw new ConfigException($"pgvector table '{_table}' is {_dimensions}-dimensional, but a {dimensions}-dimensional vector arrived");
        }
        if (_schemaReady)
        {
            _dimensions = dimensions;
            return;
        }
        await _schemaGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_schemaReady)
            {
                if (_dimensions != 0 && _dimensions != dimensions)
                {
                    throw new ConfigException($"pgvector table '{_table}' is {_dimensions}-dimensional, but a {dimensions}-dimensional vector arrived");
                }
                return;
            }
            await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
            await using (var extension = connection.CreateCommand())
            {
                extension.CommandText = "CREATE EXTENSION IF NOT EXISTS vector;";
                await extension.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
            var existing = await TableDimensionsAsync(connection, cancellationToken).ConfigureAwait(false);
            if (existing is not null && existing != dimensions)
            {
                throw new ConfigException($"pgvector table '{_table}' is {existing}-dimensional, but a {dimensions}-dimensional vector arrived");
            }
            await using (var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false))
            {
                await PostgresSchema.EnsureAsync(connection, transaction, _schema, [_table], [_table], cancellationToken)
                    .ConfigureAwait(false);
                var migrations = new PostgresMigration[]
                {
                    new(1, $"pgvector table {_table} baseline", $$"""
                        CREATE TABLE IF NOT EXISTS {{TableName()}} (
                            id            TEXT PRIMARY KEY,
                            source_uri    TEXT NOT NULL,
                            text          TEXT NOT NULL,
                            source        TEXT NOT NULL,
                            artifact_hash TEXT NOT NULL,
                            embedding     vector({{dimensions}}) NOT NULL,
                            metadata      JSONB NOT NULL DEFAULT '{}'::jsonb
                        );
                        CREATE INDEX IF NOT EXISTS {{_table}}_text_fts
                            ON {{TableName()}} USING GIN (to_tsvector('{{_textSearchConfig}}', text));
                        """),
                };
                await PostgresSchema.MigrateAsync(connection, transaction, _schema,
                    "knowledge.pgvector." + _table, migrations, cancellationToken).ConfigureAwait(false);
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            }
            _dimensions = existing ?? dimensions;
            _schemaReady = true;
        }
        finally
        {
            _schemaGate.Release();
        }
    }

    private async Task<int?> ResolveDimensionsAsync(CancellationToken cancellationToken)
    {
        if (_dimensions != 0)
        {
            return _dimensions;
        }
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        var existing = await TableDimensionsAsync(connection, cancellationToken).ConfigureAwait(false);
        if (existing is not null)
        {
            _dimensions = existing.Value;
        }
        return existing;
    }

    private async Task<int?> TableDimensionsAsync(NpgsqlConnection connection, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        if (_schema is null)
        {
            command.CommandText = """
                SELECT format_type(a.atttypid, a.atttypmod)
                FROM pg_attribute a
                JOIN pg_class c ON c.oid = a.attrelid
                JOIN pg_namespace n ON n.oid = c.relnamespace
                WHERE c.relname = @table AND n.nspname = current_schema()
                  AND a.attname = 'embedding' AND NOT a.attisdropped
                LIMIT 1;
                """;
        }
        else
        {
            command.CommandText = """
                SELECT format_type(a.atttypid, a.atttypmod)
                FROM pg_attribute a
                JOIN pg_class c ON c.oid = a.attrelid
                JOIN pg_namespace n ON n.oid = c.relnamespace
                WHERE c.relname = @table AND n.nspname = @schema
                  AND a.attname = 'embedding' AND NOT a.attisdropped
                LIMIT 1;
                """;
            command.Parameters.AddWithValue("schema", _schema);
        }
        command.Parameters.AddWithValue("table", _table);
        var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) as string;
        if (value is null)
        {
            return null;
        }
        var match = VectorTypePattern().Match(value);
        return match.Success && int.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var dimensions)
            ? dimensions
            : null;
    }

    private static string VectorLiteral(IReadOnlyList<float> vector)
    {
        var builder = new StringBuilder("[");
        for (var index = 0; index < vector.Count; index++)
        {
            if (index > 0)
            {
                builder.Append(',');
            }
            builder.Append(vector[index].ToString("R", CultureInfo.InvariantCulture));
        }
        builder.Append(']');
        return builder.ToString();
    }

    private async Task<NpgsqlConnection> OpenAsync(CancellationToken cancellationToken)
    {
        var connection = new NpgsqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        return connection;
    }

    private string TableName() => PostgresSchema.Qualified(_schema, _table);

    [GeneratedRegex(@"^[A-Za-z_][A-Za-z0-9_]*$", RegexOptions.CultureInvariant)]
    private static partial Regex IdentifierPattern();

    [GeneratedRegex(@"vector\((\d+)\)", RegexOptions.CultureInvariant)]
    private static partial Regex VectorTypePattern();
}
