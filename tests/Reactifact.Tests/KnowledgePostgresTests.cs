using Npgsql;
using Reactifact.Knowledge;
using Reactifact.Knowledge.Postgres;

namespace Reactifact.Tests;

public class KnowledgePostgresTests
{
    [Fact]
    public void Postgres_Knowledge_Stores_Validate_Arguments()
    {
        Assert.Throws<ArgumentException>(() => new PostgresDocumentArchive("Host=localhost", "bad-schema"));
        Assert.Throws<ArgumentException>(() => new PostgresJobLedger("Host=localhost", "1bad"));
        Assert.Throws<ConfigException>(() => new PgVectorIndex("Host=localhost", table: "bad-table"));
        Assert.Throws<ConfigException>(() => new PgVectorIndex("Host=localhost", textSearchConfig: "bad;drop"));
        Assert.Throws<ConfigException>(() => new PgVectorIndex("Host=localhost", dimensions: 0));
        var index = new PgVectorIndex("Host=localhost", table: "chunks", dimensions: 4, schema: null);
        Assert.Null(index.Schema);
        Assert.Equal("pgvector:chunks:", index.Signature[..16]);
        Assert.Equal(4, index.Dimensions);
    }

    [Fact]
    public async Task Postgres_Knowledge_Ledger_And_Archive_Roundtrip_When_Dsn_Configured()
    {
        var dsn = Environment.GetEnvironmentVariable("REACTIFACT_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(dsn))
        {
            return;
        }
        var schema = "reactifact_knowledge_test_" + Guid.NewGuid().ToString("N")[..10];
        try
        {
            var ledger = new PostgresJobLedger(dsn, schema);
            var spec = new IngestSpec { SourceId = "docs" };
            var job = await ledger.EnqueueAsync(spec);
            Assert.NotNull(job);
            Assert.Null(await ledger.EnqueueAsync(spec));
            var claimed = await ledger.ClaimAsync(job!.Id, "worker-1");
            Assert.NotNull(claimed);
            Assert.Equal(JobStatus.Running, claimed!.Status);
            Assert.Null(await ledger.ClaimAsync(job.Id, "worker-2"));
            await ledger.HeartbeatAsync(job.Id);
            await ledger.CancelAsync(job.Id);
            Assert.True((await ledger.GetAsync(job.Id))!.CancelRequested);
            await ledger.FinishAsync(job.Id, new IngestReport
            {
                SourceId = "docs",
                DocumentsIngested = 1,
                ChunksIndexed = 2,
            });
            var finished = await new PostgresJobLedger(dsn, schema).GetAsync(job.Id);
            Assert.Equal(JobStatus.Ok, finished!.Status);
            Assert.True(finished.CancelRequested);
            Assert.NotNull(finished.FinishedAt);
            var failed = await ledger.EnqueueAsync(new IngestSpec { SourceId = "other" });
            await ledger.ClaimAsync(failed!.Id, "worker");
            await ledger.FailAsync(failed.Id, "boom", "transient");
            Assert.Equal(JobStatus.Failed, (await ledger.GetAsync(failed.Id))!.Status);
            Assert.Equal("transient", (await ledger.GetAsync(failed.Id))!.ErrorKind);
            Assert.Equal(2, (await ledger.ListAsync(limit: 10)).Count);
            Assert.Single(await ledger.ListAsync(sourceId: "docs"));
            Assert.Single(await ledger.ListAsync(status: "failed"));

            var archive = new PostgresDocumentArchive(dsn, schema);
            var document = new Document
            {
                Uri = "guide.md",
                Title = "Guide",
                Sections = [new Section("Intro", "hello")],
                Metadata = new Dictionary<string, object?> { ["sourceUrl"] = "guide.md" },
            };
            await archive.PutAsync("docs", document);
            await archive.PutAsync("docs", document with { Title = "Guide 2" });
            var loaded = await archive.GetAsync("guide.md", "docs");
            Assert.NotNull(loaded);
            Assert.Equal("Guide 2", loaded!.Title);
            Assert.Equal("hello", loaded.Sections[0].Body);
            Assert.Single(await archive.ListDocumentsAsync("docs"));
            await archive.PutAsync("docs", document with { Uri = "second.md", Title = "Second" });
            await archive.ReconcileAsync("docs", new HashSet<string> { "guide.md" });
            Assert.Single(await archive.ListDocumentsAsync("docs"));
            Assert.Null(await archive.GetAsync("second.md", "docs"));
        }
        finally
        {
            await using var connection = new NpgsqlConnection(dsn);
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand($"DROP SCHEMA IF EXISTS \"{schema}\" CASCADE;", connection);
            await command.ExecuteNonQueryAsync();
        }
    }

    [Fact]
    public async Task PgVector_Index_Roundtrips_When_Vector_Extension_Available()
    {
        var dsn = Environment.GetEnvironmentVariable("REACTIFACT_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(dsn))
        {
            return;
        }
        await using (var probe = new NpgsqlConnection(dsn))
        {
            await probe.OpenAsync();
            await using var command = new NpgsqlCommand(
                "SELECT EXISTS(SELECT 1 FROM pg_available_extensions WHERE name = 'vector')", probe);
            if (!(bool)(await command.ExecuteScalarAsync())!)
            {
                return;
            }
        }
        var schema = "reactifact_pgvector_test_" + Guid.NewGuid().ToString("N")[..10];
        try
        {
            var index = new PgVectorIndex(dsn, "chunks", dimensions: 2, schema: schema);
            var a = new Chunk
            {
                Text = "refund alpha policy",
                SourceUri = "a.md",
                Metadata = new Dictionary<string, object?> { ["team"] = "eng", ["acl"] = new[] { "eng" }, ["chunk_index"] = 0 },
            };
            var b = new Chunk
            {
                Text = "install beta guide",
                SourceUri = "b.md",
                Metadata = new Dictionary<string, object?> { ["team"] = "ops", ["chunk_index"] = 0 },
            };
            await index.UpsertAsync(a, [1f, 0f], "src-a", "ha");
            await index.UpsertBatchAsync([(b, [0f, 1f], "hb")], "src-a");
            Assert.Equal(2, await index.CountAsync());
            var dense = await index.SearchAsync([1f, 0f], new IndexQuery { TopK = 5, SourceId = "src-a" });
            Assert.Equal("a.md", dense[0].SourceUri);
            Assert.True(dense[0].Score > 0.99);
            var filtered = await index.SearchAsync([1f, 0f], new IndexQuery
            {
                TopK = 5,
                Filters = new Dictionary<string, string> { ["team"] = "eng" },
            });
            Assert.Equal("a.md", Assert.Single(filtered).SourceUri);
            var hidden = await index.SearchAsync([1f, 0f], new IndexQuery { TopK = 5, Principals = ["sales"] });
            Assert.Equal("b.md", Assert.Single(hidden).SourceUri);
            var keyword = await index.KeywordSearchAsync("beta", new IndexQuery { TopK = 5 });
            Assert.Equal("b.md", Assert.Single(keyword).SourceUri);
            await index.ReconcileAsync("src-a", new Dictionary<string, string> { ["a.md"] = "ha" });
            Assert.Equal(1, await index.CountAsync());
            await Assert.ThrowsAsync<ConfigException>(() => index.SearchAsync([]).AsTask());
            await Assert.ThrowsAsync<ConfigException>(() => index.UpsertAsync(a, [1f, 0f, 0f], "src-a", "x").AsTask());
        }
        finally
        {
            await using var connection = new NpgsqlConnection(dsn);
            await connection.OpenAsync();
            await using var drop = new NpgsqlCommand($"DROP SCHEMA IF EXISTS \"{schema}\" CASCADE;", connection);
            await drop.ExecuteNonQueryAsync();
        }
    }
}
