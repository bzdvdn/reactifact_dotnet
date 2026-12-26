using Reactifact.Postgres;
using System.Text.Json;
using Npgsql;
using Reactifact.Knowledge;

namespace Reactifact.Knowledge.Postgres;

/// <summary>Shared PostgreSQL full-text archive of extracted documents for a worker fleet.</summary>
public sealed class PostgresDocumentArchive : IDocumentArchive
{
    private const string Table = "archived_documents";
    private const string MigrationComponent = "knowledge.document_archive";
    private readonly SemaphoreSlim _schemaGate = new(1, 1);
    private readonly string _connectionString;
    private readonly string? _schema;
    private volatile bool _schemaReady;

    /// <summary>Creates a PostgreSQL document archive.</summary>
    /// <param name="connectionString">Npgsql connection string.</param>
    /// <param name="schema">Schema name (default <c>reactifact</c>); null keeps unqualified search_path tables.</param>
    public PostgresDocumentArchive(string connectionString, string? schema = PostgresSchema.DefaultSchema)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        _connectionString = connectionString;
        _schema = PostgresSchema.Validate(schema);
    }

    /// <summary>Configured PostgreSQL schema, or null for unqualified tables.</summary>
    public string? Schema => _schema;

    /// <inheritdoc />
    public async ValueTask PutAsync(string sourceId, Document document, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceId);
        ArgumentNullException.ThrowIfNull(document);
        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = $"""
            INSERT INTO {TableName()} (source_id, uri, title, sections, metadata, updated_at)
            VALUES (@source, @uri, @title, @sections::jsonb, @metadata::jsonb, now())
            ON CONFLICT (source_id, uri) DO UPDATE SET
                title = EXCLUDED.title,
                sections = EXCLUDED.sections,
                metadata = EXCLUDED.metadata,
                updated_at = now();
            """;
        command.Parameters.AddWithValue("source", sourceId);
        command.Parameters.AddWithValue("uri", document.Uri);
        command.Parameters.AddWithValue("title", document.Title);
        command.Parameters.AddWithValue("sections", JsonSerializer.Serialize(document.Sections, JsonDefaults.Options));
        command.Parameters.AddWithValue("metadata", JsonSerializer.Serialize(document.Metadata, JsonDefaults.Options));
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask<Document?> GetAsync(string uri, string? sourceId = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(uri);
        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = sourceId is null
            ? $"SELECT uri, title, sections::text, metadata::text FROM {TableName()} WHERE uri = @uri ORDER BY source_id LIMIT 1"
            : $"SELECT uri, title, sections::text, metadata::text FROM {TableName()} WHERE source_id = @source AND uri = @uri";
        command.Parameters.AddWithValue("uri", uri);
        if (sourceId is not null)
        {
            command.Parameters.AddWithValue("source", sourceId);
        }
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? ReadDocument(reader) : null;
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<Document>> ListDocumentsAsync(string? sourceId = null, CancellationToken cancellationToken = default)
    {
        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = sourceId is null
            ? $"SELECT uri, title, sections::text, metadata::text FROM {TableName()} ORDER BY source_id, uri"
            : $"SELECT uri, title, sections::text, metadata::text FROM {TableName()} WHERE source_id = @source ORDER BY uri";
        if (sourceId is not null)
        {
            command.Parameters.AddWithValue("source", sourceId);
        }
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var items = new List<Document>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            items.Add(ReadDocument(reader));
        }
        return items;
    }

    /// <inheritdoc />
    public async ValueTask ReconcileAsync(string sourceId, IReadOnlySet<string> uris, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceId);
        ArgumentNullException.ThrowIfNull(uris);
        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var existing = new List<string>();
        await using (var select = connection.CreateCommand())
        {
            select.Transaction = transaction;
            select.CommandText = $"SELECT uri FROM {TableName()} WHERE source_id = @source";
            select.Parameters.AddWithValue("source", sourceId);
            await using var reader = await select.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                existing.Add(reader.GetString(0));
            }
        }
        foreach (var uri in existing.Where(uri => !uris.Contains(uri)))
        {
            await using var delete = connection.CreateCommand();
            delete.Transaction = transaction;
            delete.CommandText = $"DELETE FROM {TableName()} WHERE source_id = @source AND uri = @uri";
            delete.Parameters.AddWithValue("source", sourceId);
            delete.Parameters.AddWithValue("uri", uri);
            await delete.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task EnsureSchemaAsync(CancellationToken cancellationToken)
    {
        if (_schemaReady)
        {
            return;
        }
        await _schemaGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_schemaReady)
            {
                return;
            }
            await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            await PostgresSchema.EnsureAsync(connection, transaction, _schema, [Table], [Table], cancellationToken)
                .ConfigureAwait(false);
            await PostgresSchema.MigrateAsync(connection, transaction, _schema, MigrationComponent, Migrations(),
                cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            _schemaReady = true;
        }
        finally
        {
            _schemaGate.Release();
        }
    }

    private PostgresMigration[] Migrations() =>
    [
        new(1, "document archive baseline", $$"""
            CREATE TABLE IF NOT EXISTS {{TableName()}} (
                source_id  TEXT NOT NULL,
                uri        TEXT NOT NULL,
                title      TEXT NOT NULL,
                sections   JSONB NOT NULL,
                metadata   JSONB NOT NULL DEFAULT '{}'::jsonb,
                updated_at TIMESTAMPTZ NOT NULL DEFAULT now(),
                PRIMARY KEY (source_id, uri)
            );
            CREATE INDEX IF NOT EXISTS archived_documents_uri ON {{TableName()}}(uri);
            ALTER TABLE {{TableName()}} ADD COLUMN IF NOT EXISTS metadata JSONB NOT NULL DEFAULT '{}'::jsonb;
            """),
    ];

    private static Document ReadDocument(NpgsqlDataReader reader) => new()
    {
        Uri = reader.GetString(0),
        Title = reader.GetString(1),
        Sections = JsonSerializer.Deserialize<List<Section>>(reader.GetString(2), JsonDefaults.Options) ?? [],
        Metadata = JsonSerializer.Deserialize<Dictionary<string, object?>>(reader.GetString(3), JsonDefaults.Options)
                   ?? new Dictionary<string, object?>(),
    };

    private async Task<NpgsqlConnection> OpenAsync(CancellationToken cancellationToken)
    {
        var connection = new NpgsqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        return connection;
    }

    private string TableName() => PostgresSchema.Qualified(_schema, Table);
}
