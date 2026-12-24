using System.Text.Json;
using Microsoft.Data.Sqlite;
using Reactifact.Internal;

namespace Reactifact.Knowledge;

/// <summary>SQLite-backed full-text archive of extracted documents.</summary>
public sealed class SqliteDocumentArchive : IDocumentArchive
{
    private const string MigrationComponent = "knowledge.archive";

    private static readonly SqliteMigration[] SchemaMigrations =
    [
        new(1, "document archive baseline",
            (connection, transaction) => SqliteSchemaMigrations.Execute(connection, transaction, """
                CREATE TABLE IF NOT EXISTS archived_documents (
                    source_id TEXT NOT NULL,
                    uri TEXT NOT NULL,
                    title TEXT NOT NULL,
                    sections TEXT NOT NULL,
                    metadata TEXT NOT NULL DEFAULT '{}',
                    updated_at TEXT NOT NULL,
                    PRIMARY KEY (source_id, uri)
                );
                CREATE INDEX IF NOT EXISTS archived_documents_uri ON archived_documents(uri);
                """)),
    ];

    private readonly object _gate = new();
    private readonly string _path;

    /// <summary>Creates a SQLite document archive.</summary>
    public SqliteDocumentArchive(string path)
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
    public ValueTask PutAsync(string sourceId, Document document, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO archived_documents (source_id, uri, title, sections, metadata, updated_at)
                VALUES ($source, $uri, $title, $sections, $metadata, $updated)
                ON CONFLICT(source_id, uri) DO UPDATE SET
                    title = excluded.title,
                    sections = excluded.sections,
                    metadata = excluded.metadata,
                    updated_at = excluded.updated_at
                """;
            command.Parameters.AddWithValue("$source", sourceId);
            command.Parameters.AddWithValue("$uri", document.Uri);
            command.Parameters.AddWithValue("$title", document.Title);
            command.Parameters.AddWithValue("$sections", JsonSerializer.Serialize(document.Sections, JsonDefaults.Options));
            command.Parameters.AddWithValue("$metadata", JsonSerializer.Serialize(document.Metadata, JsonDefaults.Options));
            command.Parameters.AddWithValue("$updated", DateTimeOffset.UtcNow.ToString("O"));
            command.ExecuteNonQuery();
        }
        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public ValueTask<Document?> GetAsync(string uri, string? sourceId = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(uri);
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = sourceId is null
                ? "SELECT uri, title, sections, metadata FROM archived_documents WHERE uri = $uri ORDER BY source_id LIMIT 1"
                : "SELECT uri, title, sections, metadata FROM archived_documents WHERE source_id = $source AND uri = $uri";
            command.Parameters.AddWithValue("$uri", uri);
            if (sourceId is not null)
            {
                command.Parameters.AddWithValue("$source", sourceId);
            }
            using var reader = command.ExecuteReader();
            return ValueTask.FromResult(reader.Read() ? ReadDocument(reader) : null);
        }
    }

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<Document>> ListDocumentsAsync(string? sourceId = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = sourceId is null
                ? "SELECT uri, title, sections, metadata FROM archived_documents ORDER BY source_id, uri"
                : "SELECT uri, title, sections, metadata FROM archived_documents WHERE source_id = $source ORDER BY uri";
            if (sourceId is not null)
            {
                command.Parameters.AddWithValue("$source", sourceId);
            }
            using var reader = command.ExecuteReader();
            var result = new List<Document>();
            while (reader.Read())
            {
                result.Add(ReadDocument(reader));
            }
            return ValueTask.FromResult<IReadOnlyList<Document>>(result);
        }
    }

    /// <inheritdoc />
    public ValueTask ReconcileAsync(string sourceId, IReadOnlySet<string> uris, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction();
            var existing = new List<string>();
            using (var select = connection.CreateCommand())
            {
                select.Transaction = transaction;
                select.CommandText = "SELECT uri FROM archived_documents WHERE source_id = $source";
                select.Parameters.AddWithValue("$source", sourceId);
                using var reader = select.ExecuteReader();
                while (reader.Read())
                {
                    existing.Add(reader.GetString(0));
                }
            }
            foreach (var uri in existing.Where(uri => !uris.Contains(uri)))
            {
                using var delete = connection.CreateCommand();
                delete.Transaction = transaction;
                delete.CommandText = "DELETE FROM archived_documents WHERE source_id = $source AND uri = $uri";
                delete.Parameters.AddWithValue("$source", sourceId);
                delete.Parameters.AddWithValue("$uri", uri);
                delete.ExecuteNonQuery();
            }
            transaction.Commit();
        }
        return ValueTask.CompletedTask;
    }

    private static Document ReadDocument(SqliteDataReader reader) => new()
    {
        Uri = reader.GetString(0),
        Title = reader.GetString(1),
        Sections = JsonSerializer.Deserialize<List<Section>>(reader.GetString(2), JsonDefaults.Options) ?? [],
        Metadata = JsonSerializer.Deserialize<Dictionary<string, object?>>(reader.GetString(3), JsonDefaults.Options)
                   ?? new Dictionary<string, object?>(),
    };

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection($"Data Source={_path}");
        connection.Open();
        return connection;
    }
}
