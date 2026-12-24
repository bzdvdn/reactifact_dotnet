using System.Text.Json;
using Microsoft.Data.Sqlite;
using Reactifact.Internal;

namespace Reactifact.Knowledge;

/// <summary>SQLite-backed vector + keyword index with brute-force cosine and BM25 search.</summary>
public sealed class SqliteIndex : IIndexer, IKeywordIndexer, IBatchIndexer, ICountableIndex
{
    private const string MigrationComponentPrefix = "knowledge.index.";
    private readonly object _gate = new();
    private readonly string _path;
    private readonly int? _dimensions;
    private readonly string _table;

    /// <summary>Creates a SQLite index in one file.</summary>
    public SqliteIndex(string path, int? dimensions = null, string table = "knowledge_points")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        _path = System.IO.Path.GetFullPath(path);
        if (dimensions is < 1)
        {
            throw new ConfigException("dimensions must be >= 1");
        }
        ValidateIdentifier(table);
        _dimensions = dimensions;
        _table = table;
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(_path)!);
        lock (_gate)
        {
            using var connection = Open();
            SqliteMigration[] migrations =
            [
                new(1, $"index table {_table} baseline",
                    (connection, transaction) => SqliteSchemaMigrations.Execute(connection, transaction, $"""
                        CREATE TABLE IF NOT EXISTS {_table} (
                            point_id TEXT PRIMARY KEY,
                            source_id TEXT NOT NULL,
                            artifact_hash TEXT NOT NULL,
                            source_uri TEXT NOT NULL,
                            text TEXT NOT NULL,
                            metadata TEXT NOT NULL,
                            vector TEXT NOT NULL,
                            dimensions INTEGER NOT NULL
                        );
                        CREATE INDEX IF NOT EXISTS idx_{_table}_source ON {_table}(source_id);
                        """)),
            ];
            SqliteSchemaMigrations.Apply(connection, MigrationComponentPrefix + _table, migrations);
        }
    }

    /// <summary>Path of the SQLite database file.</summary>
    public string Path => _path;

    /// <inheritdoc />
    public ValueTask UpsertAsync(Chunk chunk, IReadOnlyList<float> vector, string sourceId, string artifactHash,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(chunk);
        cancellationToken.ThrowIfCancellationRequested();
        VectorMath.CheckDimensions(_dimensions, vector, "sqlite");
        lock (_gate)
        {
            using var connection = Open();
            DeleteStaleDimensionRows(connection, vector.Count);
            Insert(connection, chunk, vector, sourceId, artifactHash);
        }
        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public ValueTask UpsertBatchAsync(
        IReadOnlyList<(Chunk Chunk, IReadOnlyList<float> Vector, string ArtifactHash)> items,
        string sourceId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(items);
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction();
            foreach (var (chunk, vector, artifactHash) in items)
            {
                VectorMath.CheckDimensions(_dimensions, vector, "sqlite");
                DeleteStaleDimensionRows(connection, vector.Count, transaction);
                Insert(connection, chunk, vector, sourceId, artifactHash, transaction);
            }
            transaction.Commit();
        }
        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public ValueTask ReconcileAsync(string sourceId, IReadOnlyDictionary<string, string> current,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction();
            var rows = new List<(string PointId, string Uri, string Hash)>();
            using (var select = connection.CreateCommand())
            {
                select.Transaction = transaction;
                select.CommandText = $"SELECT point_id, source_uri, artifact_hash FROM {_table} WHERE source_id = $source";
                select.Parameters.AddWithValue("$source", sourceId);
                using var reader = select.ExecuteReader();
                while (reader.Read())
                {
                    rows.Add((reader.GetString(0), reader.GetString(1), reader.GetString(2)));
                }
            }
            foreach (var row in rows)
            {
                if (!current.TryGetValue(row.Uri, out var hash) ||
                    !string.Equals(hash, row.Hash, StringComparison.Ordinal))
                {
                    using var delete = connection.CreateCommand();
                    delete.Transaction = transaction;
                    delete.CommandText = $"DELETE FROM {_table} WHERE point_id = $id";
                    delete.Parameters.AddWithValue("$id", row.PointId);
                    delete.ExecuteNonQuery();
                }
            }
            transaction.Commit();
        }
        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<SearchHit>> SearchAsync(IReadOnlyList<float> vector, IndexQuery? query = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        query ??= new IndexQuery();
        VectorMath.CheckDimensions(_dimensions, vector, "sqlite");
        var points = Load(query, cancellationToken);
        var scored = points
            .Select(point => (Point: point, Score: VectorMath.Clamp(VectorMath.Cosine(vector, point.Vector))))
            .OrderByDescending(item => item.Score)
            .Take(Math.Max(0, query.TopK))
            .Select(item => item.Point.ToHit(item.Score))
            .ToArray();
        return ValueTask.FromResult<IReadOnlyList<SearchHit>>(scored);
    }

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<SearchHit>> KeywordSearchAsync(string text, IndexQuery? query = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        query ??= new IndexQuery();
        var queryTokens = KeywordSearch.Tokenize(text);
        if (queryTokens.Count == 0)
        {
            return ValueTask.FromResult<IReadOnlyList<SearchHit>>([]);
        }
        var points = Load(query, cancellationToken);
        var documents = points.Select(point => KeywordSearch.Tokenize(point.Text)).ToArray();
        var scores = KeywordSearch.Bm25Scores(queryTokens, documents);
        var hits = points.Select((point, index) => (Point: point, Score: scores[index]))
            .Where(item => item.Score > 0)
            .OrderByDescending(item => item.Score)
            .Take(Math.Max(0, query.TopK))
            .Select(item => item.Point.ToHit(item.Score))
            .ToArray();
        return ValueTask.FromResult<IReadOnlyList<SearchHit>>(hits);
    }

    /// <inheritdoc />
    public ValueTask<int> CountAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"SELECT COUNT(*) FROM {_table}";
            return ValueTask.FromResult(Convert.ToInt32(command.ExecuteScalar()));
        }
    }

    private List<Point> Load(IndexQuery query, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var result = new List<Point>();
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"SELECT source_uri, text, metadata, vector FROM {_table}" +
                                  (query.SourceId is null ? "" : " WHERE source_id = $source");
            if (query.SourceId is not null)
            {
                command.Parameters.AddWithValue("$source", query.SourceId);
            }
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var metadata = JsonSerializer.Deserialize<Dictionary<string, object?>>(reader.GetString(2), JsonDefaults.Options)
                               ?? new Dictionary<string, object?>();
                if (!FilterSupport.Matches(metadata, query.Filters) ||
                    !FilterSupport.AclVisible(metadata, query.Principals))
                {
                    continue;
                }
                var vector = JsonSerializer.Deserialize<float[]>(reader.GetString(3), JsonDefaults.Options) ?? [];
                result.Add(new Point(reader.GetString(0), reader.GetString(1), metadata, vector));
            }
        }
        return result;
    }

    private void Insert(SqliteConnection connection, Chunk chunk, IReadOnlyList<float> vector,
        string sourceId, string artifactHash, SqliteTransaction? transaction = null)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            INSERT INTO {_table} (point_id, source_id, artifact_hash, source_uri, text, metadata, vector, dimensions)
            VALUES ($id, $source, $hash, $uri, $text, $metadata, $vector, $dimensions)
            ON CONFLICT(point_id) DO UPDATE SET
                source_id = excluded.source_id,
                artifact_hash = excluded.artifact_hash,
                source_uri = excluded.source_uri,
                text = excluded.text,
                metadata = excluded.metadata,
                vector = excluded.vector,
                dimensions = excluded.dimensions
            """;
        command.Parameters.AddWithValue("$id", PointIds.ChunkPointId(chunk).ToString());
        command.Parameters.AddWithValue("$source", sourceId);
        command.Parameters.AddWithValue("$hash", artifactHash);
        command.Parameters.AddWithValue("$uri", chunk.SourceUri);
        command.Parameters.AddWithValue("$text", chunk.Text);
        command.Parameters.AddWithValue("$metadata", JsonSerializer.Serialize(chunk.Metadata, JsonDefaults.Options));
        command.Parameters.AddWithValue("$vector", JsonSerializer.Serialize(vector, JsonDefaults.Options));
        command.Parameters.AddWithValue("$dimensions", vector.Count);
        command.ExecuteNonQuery();
    }

    private void DeleteStaleDimensionRows(SqliteConnection connection, int dimensions, SqliteTransaction? transaction = null)
    {
        if (_dimensions is not null)
        {
            return;
        }
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"DELETE FROM {_table} WHERE dimensions <> $dimensions";
        command.Parameters.AddWithValue("$dimensions", dimensions);
        command.ExecuteNonQuery();
    }

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection($"Data Source={_path}");
        connection.Open();
        return connection;
    }

    private static void ValidateIdentifier(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || !value.All(ch => char.IsLetterOrDigit(ch) || ch == '_'))
        {
            throw new ConfigException("table name must be a simple identifier");
        }
    }

    private sealed record Point(string SourceUri, string Text, Dictionary<string, object?> Metadata, IReadOnlyList<float> Vector)
    {
        public SearchHit ToHit(double score) => new()
        {
            Text = Text,
            SourceUri = SourceUri,
            Metadata = new Dictionary<string, object?>(Metadata),
            Score = score,
        };
    }
}
