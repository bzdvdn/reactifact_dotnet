using System.Text.Json;
using Microsoft.Data.Sqlite;
using Reactifact.Internal;

namespace Reactifact.Knowledge;

/// <summary>SQLite-backed incremental doc store with run history.</summary>
public sealed class SqliteDocStore : IAsyncDocStore
{
    private const string MigrationComponent = "knowledge.docstore";

    private static readonly SqliteMigration[] SchemaMigrations =
    [
        new(1, "doc store baseline",
            (connection, transaction) => SqliteSchemaMigrations.Execute(connection, transaction, """
                CREATE TABLE IF NOT EXISTS sources (
                    source_id TEXT PRIMARY KEY,
                    signature TEXT NOT NULL
                );
                CREATE TABLE IF NOT EXISTS documents (
                    source_id TEXT NOT NULL,
                    uri TEXT NOT NULL,
                    content TEXT NOT NULL,
                    listing TEXT,
                    PRIMARY KEY (source_id, uri)
                );
                CREATE INDEX IF NOT EXISTS idx_documents_source ON documents(source_id);
                CREATE TABLE IF NOT EXISTS runs (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    source_id TEXT NOT NULL,
                    at TEXT NOT NULL,
                    ok INTEGER NOT NULL,
                    error TEXT NOT NULL DEFAULT '',
                    duration_seconds REAL NOT NULL DEFAULT 0,
                    documents INTEGER NOT NULL DEFAULT 0,
                    chunks INTEGER NOT NULL DEFAULT 0,
                    changed INTEGER NOT NULL DEFAULT 0,
                    skipped INTEGER NOT NULL DEFAULT 0,
                    deleted INTEGER NOT NULL DEFAULT 0,
                    embed_cache_hits INTEGER NOT NULL DEFAULT 0,
                    embed_cache_misses INTEGER NOT NULL DEFAULT 0
                );
                CREATE INDEX IF NOT EXISTS idx_runs_source ON runs(source_id, id DESC);
                """)),
    ];

    private readonly object _gate = new();
    private readonly string _path;

    /// <summary>Creates a SQLite doc store.</summary>
    public SqliteDocStore(string path)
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

    /// <inheritdoc />
    public string Path => _path;

    /// <inheritdoc />
    public DocEntry? Entry(string sourceId, string signature, string uri)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var check = connection.CreateCommand();
            check.CommandText = "SELECT signature FROM sources WHERE source_id = $source";
            check.Parameters.AddWithValue("$source", sourceId);
            if (check.ExecuteScalar() as string != signature)
            {
                return null;
            }
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT content, listing FROM documents WHERE source_id = $source AND uri = $uri";
            command.Parameters.AddWithValue("$source", sourceId);
            command.Parameters.AddWithValue("$uri", uri);
            using var reader = command.ExecuteReader();
            return reader.Read()
                ? new DocEntry(reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetString(1))
                : null;
        }
    }

    /// <inheritdoc />
    public int Commit(string sourceId, string signature, IReadOnlyDictionary<string, DocEntry> current)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction();
            var previous = new HashSet<string>(StringComparer.Ordinal);
            using (var select = connection.CreateCommand())
            {
                select.Transaction = transaction;
                select.CommandText = "SELECT uri FROM documents WHERE source_id = $source";
                select.Parameters.AddWithValue("$source", sourceId);
                using var reader = select.ExecuteReader();
                while (reader.Read())
                {
                    previous.Add(reader.GetString(0));
                }
            }
            using (var upsertSource = connection.CreateCommand())
            {
                upsertSource.Transaction = transaction;
                upsertSource.CommandText = """
                    INSERT INTO sources (source_id, signature) VALUES ($source, $signature)
                    ON CONFLICT(source_id) DO UPDATE SET signature = excluded.signature
                    """;
                upsertSource.Parameters.AddWithValue("$source", sourceId);
                upsertSource.Parameters.AddWithValue("$signature", signature);
                upsertSource.ExecuteNonQuery();
            }
            using (var delete = connection.CreateCommand())
            {
                delete.Transaction = transaction;
                delete.CommandText = "DELETE FROM documents WHERE source_id = $source";
                delete.Parameters.AddWithValue("$source", sourceId);
                delete.ExecuteNonQuery();
            }
            foreach (var pair in current)
            {
                using var insert = connection.CreateCommand();
                insert.Transaction = transaction;
                insert.CommandText = "INSERT INTO documents (source_id, uri, content, listing) VALUES ($source, $uri, $content, $listing)";
                insert.Parameters.AddWithValue("$source", sourceId);
                insert.Parameters.AddWithValue("$uri", pair.Key);
                insert.Parameters.AddWithValue("$content", pair.Value.Content);
                insert.Parameters.AddWithValue("$listing", (object?)pair.Value.Listing ?? DBNull.Value);
                insert.ExecuteNonQuery();
            }
            transaction.Commit();
            return previous.Count(uri => !current.ContainsKey(uri));
        }
    }

    /// <inheritdoc />
    public void Save()
    {
        // Transactional backend: nothing buffered.
    }

    /// <inheritdoc />
    public void RecordRun(string sourceId, RunRecord record)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction();
            using (var insert = connection.CreateCommand())
            {
                insert.Transaction = transaction;
                insert.CommandText = """
                    INSERT INTO runs (source_id, at, ok, error, duration_seconds, documents, chunks,
                                      changed, skipped, deleted, embed_cache_hits, embed_cache_misses)
                    VALUES ($source, $at, $ok, $error, $duration, $documents, $chunks,
                            $changed, $skipped, $deleted, $hits, $misses)
                    """;
                insert.Parameters.AddWithValue("$source", sourceId);
                insert.Parameters.AddWithValue("$at", record.At);
                insert.Parameters.AddWithValue("$ok", record.Ok ? 1 : 0);
                insert.Parameters.AddWithValue("$error", record.Error);
                insert.Parameters.AddWithValue("$duration", record.DurationSeconds);
                insert.Parameters.AddWithValue("$documents", record.Documents);
                insert.Parameters.AddWithValue("$chunks", record.Chunks);
                insert.Parameters.AddWithValue("$changed", record.Changed);
                insert.Parameters.AddWithValue("$skipped", record.Skipped);
                insert.Parameters.AddWithValue("$deleted", record.Deleted);
                insert.Parameters.AddWithValue("$hits", record.EmbedCacheHits);
                insert.Parameters.AddWithValue("$misses", record.EmbedCacheMisses);
                insert.ExecuteNonQuery();
            }
            using (var prune = connection.CreateCommand())
            {
                prune.Transaction = transaction;
                prune.CommandText = """
                    DELETE FROM runs WHERE source_id = $source AND id NOT IN (
                        SELECT id FROM runs WHERE source_id = $source ORDER BY id DESC LIMIT 10)
                    """;
                prune.Parameters.AddWithValue("$source", sourceId);
                prune.ExecuteNonQuery();
            }
            transaction.Commit();
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<RunRecord> Runs(string sourceId)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT at, ok, error, duration_seconds, documents, chunks, changed, skipped, deleted,
                       embed_cache_hits, embed_cache_misses
                FROM runs WHERE source_id = $source ORDER BY id DESC LIMIT 10
                """;
            command.Parameters.AddWithValue("$source", sourceId);
            using var reader = command.ExecuteReader();
            var result = new List<RunRecord>();
            while (reader.Read())
            {
                result.Add(new RunRecord
                {
                    At = reader.GetString(0),
                    Ok = reader.GetInt64(1) != 0,
                    Error = reader.GetString(2),
                    DurationSeconds = reader.GetDouble(3),
                    Documents = reader.GetInt32(4),
                    Chunks = reader.GetInt32(5),
                    Changed = reader.GetInt32(6),
                    Skipped = reader.GetInt32(7),
                    Deleted = reader.GetInt32(8),
                    EmbedCacheHits = reader.GetInt32(9),
                    EmbedCacheMisses = reader.GetInt32(10),
                });
            }
            return result;
        }
    }

    /// <inheritdoc />
    public RunRecord? LastRun(string sourceId) => Runs(sourceId).FirstOrDefault();

    /// <inheritdoc />
    public IReadOnlyList<(string SourceId, int Documents)> Sources()
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT s.source_id, COUNT(d.uri) FROM sources s
                LEFT JOIN documents d ON d.source_id = s.source_id
                GROUP BY s.source_id ORDER BY s.source_id
                """;
            using var reader = command.ExecuteReader();
            var result = new List<(string, int)>();
            while (reader.Read())
            {
                result.Add((reader.GetString(0), reader.GetInt32(1)));
            }
            return result;
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<Dictionary<string, object?>> Snapshot(int history = 10)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT source_id, signature FROM sources ORDER BY source_id";
            var result = new List<Dictionary<string, object?>>();
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var source = reader.GetString(0);
                result.Add(new Dictionary<string, object?>
                {
                    ["source_id"] = source,
                    ["signature"] = reader.GetString(1),
                    ["documents"] = CountDocuments(connection, source),
                    ["runs"] = Runs(source).Take(history).Select(run => new Dictionary<string, object?>
                    {
                        ["at"] = run.At,
                        ["ok"] = run.Ok,
                        ["error"] = run.Error,
                        ["duration_seconds"] = run.DurationSeconds,
                        ["documents"] = run.Documents,
                        ["chunks"] = run.Chunks,
                        ["changed"] = run.Changed,
                        ["skipped"] = run.Skipped,
                        ["deleted"] = run.Deleted,
                        ["embed_cache_hits"] = run.EmbedCacheHits,
                        ["embed_cache_misses"] = run.EmbedCacheMisses,
                    }).ToArray(),
                });
            }
            return result;
        }
    }

    /// <inheritdoc />
    public ValueTask<DocEntry?> EntryAsync(
        string sourceId, string signature, string uri, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return new ValueTask<DocEntry?>(Task.Run(() => Entry(sourceId, signature, uri), cancellationToken));
    }

    /// <inheritdoc />
    public ValueTask<int> CommitAsync(
        string sourceId,
        string signature,
        IReadOnlyDictionary<string, DocEntry> current,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return new ValueTask<int>(Task.Run(() => Commit(sourceId, signature, current), cancellationToken));
    }

    /// <inheritdoc />
    public ValueTask SaveAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public ValueTask RecordRunAsync(
        string sourceId, RunRecord record, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return new ValueTask(Task.Run(() => RecordRun(sourceId, record), cancellationToken));
    }

    private static int CountDocuments(SqliteConnection connection, string source)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM documents WHERE source_id = $source";
        command.Parameters.AddWithValue("$source", source);
        return Convert.ToInt32(command.ExecuteScalar());
    }

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection($"Data Source={_path}");
        connection.Open();
        return connection;
    }
}
