using Npgsql;
using Reactifact;
using Reactifact.Postgres;

namespace Reactifact.Tests;

public class PostgresStoreTests
{
    private sealed record Seed(string Text);
    private sealed record Answer(string Text);

    [Fact]
    public void Postgres_Stores_Validate_Schema_Identifiers()
    {
        Assert.Throws<ArgumentException>(() => new PostgresSessionStore("Host=localhost", "bad-schema"));
        Assert.Throws<ArgumentException>(() => new PostgresTraceStore("Host=localhost", "1bad"));
        Assert.Throws<ArgumentException>(() => new PostgresSessionStore("Host=localhost", "public;drop"));
        var store = new PostgresTraceStore("Host=localhost", schema: null);
        Assert.Null(store.Schema);
    }

    [Fact]
    public async Task Postgres_Session_And_Trace_Stores_Roundtrip_When_Dsn_Configured()
    {
        var dsn = Environment.GetEnvironmentVariable("REACTIFACT_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(dsn))
        {
            return;
        }
        var schema = "reactifact_test_" + Guid.NewGuid().ToString("N")[..12];
        try
        {
            var context = new Context();
            context.Create(new Seed("pg"), "seed");
            context.ApplyPatch(new Patch().Create(new Answer("ok"), "answer:1"));
            var sessions = new PostgresSessionStore(dsn, schema);
            sessions.Save("user/42: сессия", context);
            sessions.Save("second", context);

            var reopenedSessions = new PostgresSessionStore(dsn, schema);
            Assert.Equal(["second", "user/42: сессия"], reopenedSessions.List().ToArray());
            var loaded = reopenedSessions.Load("user/42: сессия");
            Assert.NotNull(loaded);
            Assert.Equal(ContextHashing.ContextHash(context), ContextHashing.ContextHash(loaded!));
            Assert.Equal("ok", loaded.Require<Answer>("answer:1").Data.Text);
            Assert.Null(reopenedSessions.Load("missing"));
            var changed = new Context();
            changed.Create(new Seed("changed"), "seed");
            reopenedSessions.Save("second", changed);
            Assert.Equal("changed", reopenedSessions.Load("second")!.Require<Seed>("seed").Data.Text);
            Assert.True(reopenedSessions.Delete("second"));
            Assert.False(reopenedSessions.Delete("second"));
            Assert.Equal(["user/42: сессия"], reopenedSessions.List().ToArray());

            var historyContext = new Context();
            historyContext.Create(new Seed("history"), "seed");
            historyContext.ApplyPatch(new Patch().Create(new Answer("first"), "answer:h"));
            var historyStore = new PostgresSessionStore(dsn, schema);
            historyStore.Save("history", historyContext);
            var appended = historyContext.Branch();
            appended.ApplyPatch(new Patch().Update("answer:h", new Answer("second")));
            historyStore.Save("history", appended);
            var loadedHistory = new PostgresSessionStore(dsn, schema).Load("history")!;
            Assert.Equal(2, loadedHistory.Version);
            Assert.Equal("second", loadedHistory.Require<Answer>("answer:h").Data.Text);
            Assert.Equal(2, loadedHistory.Checkpoints().Count);
            var forked = historyStore.Fork("history", "history-fork", atVersion: 1);
            Assert.Equal("first", forked.Require<Answer>("answer:h").Data.Text);
            Assert.Equal("first", historyStore.Load("history-fork")!.Require<Answer>("answer:h").Data.Text);
            var compacting = new PostgresSessionStore(dsn, schema, compactEvery: 1);
            compacting.Save("compact", historyContext);
            compacting.Save("compact", appended);
            Assert.Equal("second", compacting.Load("compact")!.Require<Answer>("answer:h").Data.Text);

            var flow = new Flow("pg-trace");
            var seed = flow.Input<Seed>();
            var answer = flow.Node<Answer>(
                "answer",
                ctx => new Answer(ctx.Value<Seed>(seed).Text),
                Inputs.Of(("seed", seed)));
            flow.Output(answer);
            var traces = new PostgresTraceStore(dsn, schema);
            var app = flow.BuildApplication(new RunConfig { Traces = true, TraceStore = traces });
            var first = await app.RunAsync(new Seed("one"));
            var second = await app.RunAsync(new Seed("two"));

            var reopenedTraces = new PostgresTraceStore(dsn, schema);
            Assert.Equal(second.Trace!.Id, reopenedTraces.Latest()!.Id);
            Assert.Equal(first.Trace!.Id, reopenedTraces.Get(first.Trace.Id)!.Id);
            Assert.Equal([first.Trace.Id, second.Trace.Id],
                reopenedTraces.List().Select(trace => trace.Id).ToArray());
            Assert.Equal("answer", Assert.Single(reopenedTraces.Latest()!.Spans).Node);
            Assert.Equal(second.Hash, reopenedTraces.Latest()!.Hash);
            Assert.Equal(second.Trace.Id, (await reopenedTraces.LatestAsync())!.Id);
            Assert.Equal(first.Trace.Id, (await reopenedTraces.GetAsync(first.Trace.Id))!.Id);
            Assert.Equal(2, (await reopenedTraces.ListAsync()).Count);
            var checkpoints = new PostgresCheckpointStore(dsn, schema);
            Assert.Null(checkpoints.Load());
            checkpoints.Save(context);
            Assert.Equal(ContextHashing.ContextHash(context), ContextHashing.ContextHash(checkpoints.Load()!));
            Assert.True(checkpoints.Delete());
            Assert.Null(checkpoints.Load());
            Assert.False(checkpoints.Delete());
            await checkpoints.SaveAsync(context);
            Assert.Equal(ContextHashing.ContextHash(context), ContextHashing.ContextHash((await checkpoints.LoadAsync())!));
            Assert.True(await checkpoints.DeleteAsync());
            Assert.Null(await checkpoints.LoadAsync());
            Assert.False(await checkpoints.DeleteAsync());

            Assert.Equal(2, reopenedTraces.TagRuns([first.Trace.Id, second.Trace.Id], "review", note: "look"));
            var tags = reopenedTraces.ListTags();
            Assert.Equal("review", Assert.Single(tags).Name);
            Assert.Equal(2, tags[0].Count);
            var annotations = reopenedTraces.Annotations(first.Trace.Id);
            Assert.Equal("look", Assert.Single(annotations).Note);
            reopenedTraces.SetTagColor("review", "#ff0000");
            Assert.Equal("#ff0000", reopenedTraces.ListTags()[0].Color);
            reopenedTraces.RenameTag("review", "checked");
            Assert.Equal("checked", Assert.Single(reopenedTraces.Annotations(first.Trace.Id)).Tag);
            Assert.Equal(1, reopenedTraces.UntagRuns([first.Trace.Id], "checked"));
            reopenedTraces.DeleteTag("checked");
            Assert.Empty(reopenedTraces.ListTags());

            var retained = new PostgresTraceStore(dsn, schema, maxTraces: 1);
            retained.Save(second.Trace!);
            Assert.Single(retained.List());

            reopenedTraces.Clear();
            Assert.Null(reopenedTraces.Latest());
            Assert.Empty(reopenedTraces.List());

            await reopenedTraces.SaveAsync(second.Trace!);
            Assert.Equal(second.Trace.Id, (await reopenedTraces.LatestAsync())!.Id);
            var page = await reopenedTraces.QueryAsync(new TraceQuery { Limit = 10 });
            Assert.Equal(1, page.Total);
            Assert.Equal(1, await reopenedTraces.TagRunsAsync([second.Trace.Id], "async-review", "async"));
            Assert.Equal("async-review", Assert.Single(await reopenedTraces.ListTagsAsync()).Name);
            Assert.Equal("async", Assert.Single(await reopenedTraces.AnnotationsAsync(second.Trace.Id)).Note);
            Assert.Equal(1, await reopenedTraces.UntagRunsAsync([second.Trace.Id], "async-review"));
            await reopenedTraces.ClearAsync();
            Assert.Empty(await reopenedTraces.ListAsync());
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

    [Fact]
    public async Task Postgres_Session_Store_Allows_Concurrent_Different_Sessions_When_Dsn_Configured()
    {
        var dsn = Environment.GetEnvironmentVariable("REACTIFACT_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(dsn))
        {
            return;
        }
        var schema = "reactifact_conc_" + Guid.NewGuid().ToString("N")[..12];
        try
        {
            var store = new PostgresSessionStore(dsn, schema);
            var tasks = Enumerable.Range(0, 8).Select(index => Task.Run(async () =>
            {
                var context = new Context();
                context.Create(new Seed($"session-{index}"), "seed");
                await store.SaveAsync($"session-{index}", context);
                var loaded = await store.LoadAsync($"session-{index}");
                Assert.NotNull(loaded);
                Assert.Equal($"session-{index}", loaded!.Require<Seed>("seed").Data.Text);
            })).ToArray();
            await Task.WhenAll(tasks);
            var ids = await store.ListAsync();
            Assert.Equal(8, ids.Count);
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

    [Fact]
    public async Task Postgres_Trace_Store_Allows_Concurrent_Saves_When_Dsn_Configured()
    {
        var dsn = Environment.GetEnvironmentVariable("REACTIFACT_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(dsn))
        {
            return;
        }
        var schema = "reactifact_tconc_" + Guid.NewGuid().ToString("N")[..12];
        try
        {
            var store = new PostgresTraceStore(dsn, schema);
            await Task.WhenAll(Enumerable.Range(0, 8).Select(index => Task.Run(async () =>
            {
                var trace = new RunTrace
                {
                    Id = $"concurrent-trace-{index}",
                    Flow = "concurrent",
                    Outcome = RunOutcome.Completed,
                    StartedAt = DateTimeOffset.UtcNow,
                    DurationMs = 1,
                    Hash = $"hash-{index}",
                };
                await store.SaveAsync(trace);
            })));
            Assert.Equal(8, store.List().Count);
            Assert.Equal("hash-7", store.Get("concurrent-trace-7")!.Hash);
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

    [Fact]
    public async Task Postgres_Session_Store_Rejects_Stale_Revisions_When_Dsn_Configured()
    {
        var dsn = Environment.GetEnvironmentVariable("REACTIFACT_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(dsn))
        {
            return;
        }
        var schema = "reactifact_rev_" + Guid.NewGuid().ToString("N")[..12];
        try
        {
            var store = new PostgresSessionStore(dsn, schema);
            var context = new Context();
            context.Create(new Seed("one"), "seed");
            Assert.Null(store.LoadVersioned("s", out var missing));
            Assert.Equal(0, missing);
            Assert.True(store.TrySave("s", context, null, out var first));
            Assert.Equal(1, first);
            Assert.NotNull(store.LoadVersioned("s", out var loadedRevision));
            Assert.Equal(1, loadedRevision);
            Assert.False(store.TrySave("s", context, null, out _));
            Assert.False(store.TrySave("s", context, 0, out _));
            Assert.True(store.TrySave("s", context, 1, out var second));
            Assert.Equal(2, second);
            Assert.False(store.TrySave("s", context, 1, out _));

            var (asyncSaved, asyncRevision) = await store.TrySaveAsync("async", context, null);
            Assert.True(asyncSaved);
            Assert.Equal(1, asyncRevision);
            Assert.True(await store.TryClaimOwnerAsync("async", "alice"));
            Assert.Equal("alice", await store.GetOwnerAsync("async"));
            Assert.False(await store.TryClaimOwnerAsync("async", "bob"));
            Assert.True(await store.TryClaimOwnerAsync("async", "alice"));
            var (asyncLoaded, asyncLoadedRevision) = await store.LoadVersionedAsync("async");
            Assert.NotNull(asyncLoaded);
            Assert.Equal(1, asyncLoadedRevision);
            Assert.Equal((false, 0L), await store.TrySaveAsync("async", context, 0));
            Assert.True(await store.DeleteAsync("async"));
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
