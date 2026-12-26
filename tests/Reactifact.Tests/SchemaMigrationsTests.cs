using Microsoft.Data.Sqlite;
using Npgsql;
using Reactifact;
using Reactifact.Knowledge;
using Reactifact.Postgres;
using Reactifact.Knowledge.Postgres;
using Reactifact.Sqlite;

namespace Reactifact.Tests;

public class SchemaMigrationsTests
{
    private sealed record Seed(string Text);

    private static long Scalar(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToInt64(command.ExecuteScalar());
    }

    [Fact]
    public void SqliteSessionStore_Upgrades_Legacy_Schema_And_Records_Migration()
    {
        var directory = Path.Combine(Path.GetTempPath(), "reactifact-migrations", Guid.NewGuid().ToString("N"));
        var database = Path.Combine(directory, "sessions.db");
        try
        {
            Directory.CreateDirectory(directory);
            var context = new Context();
            context.Create(new Seed("legacy"), "seed");
            var json = ContextSerializer.ToJson(context);
            using (var connection = new SqliteConnection($"Data Source={database}"))
            {
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = """
                    CREATE TABLE reactifact_sessions (
                        session_id TEXT PRIMARY KEY NOT NULL,
                        json TEXT NOT NULL,
                        updated_at TEXT NOT NULL
                    );
                    INSERT INTO reactifact_sessions (session_id, json, updated_at)
                    VALUES ('legacy', $json, '2026-01-01T00:00:00Z');
                    """;
                command.Parameters.AddWithValue("$json", json);
                command.ExecuteNonQuery();
            }

            var store = new SqliteSessionStore(database);
            var loaded = store.Load("legacy");
            Assert.NotNull(loaded);
            Assert.Equal("legacy", loaded!.Require<Seed>("seed").Data.Text);

            using (var connection = new SqliteConnection($"Data Source={database}"))
            {
                connection.Open();
                var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                using (var info = connection.CreateCommand())
                {
                    info.CommandText = "PRAGMA table_info(reactifact_sessions);";
                    using var reader = info.ExecuteReader();
                    while (reader.Read())
                    {
                        columns.Add(reader.GetString(1));
                    }
                }
                Assert.Contains("revision", columns);
                Assert.Contains("owner_id", columns);
                Assert.Equal(2, Scalar(connection,
                    "SELECT MAX(version) FROM reactifact_schema_migrations WHERE component = 'sessions';"));
                Assert.Equal(2, Scalar(connection, "SELECT COUNT(*) FROM reactifact_schema_migrations;"));
            }

            _ = new SqliteSessionStore(database);
            using (var connection = new SqliteConnection($"Data Source={database}"))
            {
                connection.Open();
                Assert.Equal(2, Scalar(connection, "SELECT COUNT(*) FROM reactifact_schema_migrations;"));
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    public void SqliteStores_Record_Independent_Migration_Components_Idempotently()
    {
        var directory = Path.Combine(Path.GetTempPath(), "reactifact-migrations", Guid.NewGuid().ToString("N"));
        var database = Path.Combine(directory, "app.db");
        try
        {
            Directory.CreateDirectory(directory);
            _ = new SqliteTraceStore(database);
            _ = new SqliteDocStore(database);
            _ = new SqliteDocumentArchive(database);
            _ = new SqliteIndex(database, dimensions: 2, table: "points_a");
            _ = new SqliteIndex(database, dimensions: 2, table: "points_b");
            _ = new SqliteJobLedger(database);

            // Reconstructing stores must not re-apply recorded migrations.
            _ = new SqliteTraceStore(database);
            _ = new SqliteDocStore(database);
            _ = new SqliteDocumentArchive(database);
            _ = new SqliteIndex(database, dimensions: 2, table: "points_a");
            _ = new SqliteIndex(database, dimensions: 2, table: "points_b");
            _ = new SqliteJobLedger(database);

            using var connection = new SqliteConnection($"Data Source={database}");
            connection.Open();
            var rows = new List<string>();
            using (var command = connection.CreateCommand())
            {
                command.CommandText = """
                    SELECT component, MAX(version), COUNT(*)
                    FROM reactifact_schema_migrations
                    GROUP BY component
                    ORDER BY component;
                    """;
                using var reader = command.ExecuteReader();
                while (reader.Read())
                {
                    rows.Add($"{reader.GetString(0)}:{reader.GetInt32(1)}:{reader.GetInt32(2)}");
                }
            }
            Assert.Equal(
                new[]
                {
                    "knowledge.archive:1:1",
                    "knowledge.docstore:1:1",
                    "knowledge.index.points_a:1:1",
                    "knowledge.index.points_b:1:1",
                    "knowledge.jobs:1:1",
                    "traces:1:1",
                },
                rows);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    public async Task PostgresStores_Record_Schema_Migrations_When_Dsn_Configured()
    {
        var dsn = Environment.GetEnvironmentVariable("REACTIFACT_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(dsn))
        {
            return;
        }
        var schema = "reactifact_mig_" + Guid.NewGuid().ToString("N")[..12];
        try
        {
            _ = new PostgresSessionStore(dsn, schema).List();
            _ = new PostgresTraceStore(dsn, schema).List();
            _ = new PostgresCheckpointStore(dsn, schema).Load();
            _ = await new PostgresDocumentArchive(dsn, schema).ListDocumentsAsync();
            _ = await new PostgresJobLedger(dsn, schema).ListAsync();
            var vectors = new PgVectorIndex(dsn, table: "mig_chunks", dimensions: 2, schema: schema);
            await vectors.UpsertBatchAsync(
                [(new Chunk { Text = "hello", SourceUri = "doc://1" }, new[] { 0f, 1f }, "hash")],
                "src");

            // Reopening stores must not duplicate ledger rows.
            _ = new PostgresSessionStore(dsn, schema).List();
            _ = new PostgresTraceStore(dsn, schema).List();
            _ = new PostgresCheckpointStore(dsn, schema).Load();

            await using var connection = new NpgsqlConnection(dsn);
            await connection.OpenAsync();
            var components = new Dictionary<string, (int Version, int Count)>(StringComparer.Ordinal);
            await using (var command = new NpgsqlCommand(
                $"""
                SELECT component, MAX(version), COUNT(*)
                FROM "{schema}"."reactifact_schema_migrations"
                GROUP BY component;
                """, connection))
            await using (var reader = await command.ExecuteReaderAsync())
            {
                while (await reader.ReadAsync())
                {
                    components[reader.GetString(0)] = (reader.GetInt32(1), (int)reader.GetInt64(2));
                }
            }
            foreach (var component in new[]
                     {
                         "sessions",
                         "traces",
                         "checkpoints",
                         "knowledge.document_archive",
                         "knowledge.jobs",
                         "knowledge.pgvector.mig_chunks",
                     })
            {
                Assert.True(components.ContainsKey(component), $"missing migration ledger row for {component}");
                Assert.Equal(1, components[component].Version);
                Assert.Equal(1, components[component].Count);
            }
        }
        finally
        {
            try
            {
                await using var connection = new NpgsqlConnection(dsn);
                await connection.OpenAsync();
                await using var command = new NpgsqlCommand($"DROP SCHEMA IF EXISTS \"{schema}\" CASCADE;", connection);
                await command.ExecuteNonQueryAsync();
            }
            catch (Exception)
            {
                // Cleanup is best-effort for local integration tests.
            }
        }
    }
}
