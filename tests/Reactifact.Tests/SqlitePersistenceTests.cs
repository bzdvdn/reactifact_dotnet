using Microsoft.Data.Sqlite;
using Reactifact;
using Reactifact.Sqlite;

namespace Reactifact.Tests;

public class SqlitePersistenceTests
{
    private sealed record Seed(string Text);
    private sealed record Answer(string Text);

    [Fact]
    public void SqliteSessionStore_Persists_And_Lists_Sessions()
    {
        var directory = Path.Combine(Path.GetTempPath(), "reactifact-sqlite-tests", Guid.NewGuid().ToString("N"));
        var database = Path.Combine(directory, "sessions.db");
        try
        {
            var context = new Context();
            context.Create(new Seed("sqlite"), "seed");
            context.ApplyPatch(new Patch().Create(new Answer("ok"), "answer:1"));
            var store = new SqliteSessionStore(database);
            store.Save("user/42: сессия", context);
            store.Save("second", context);

            var reopened = new SqliteSessionStore(database);
            Assert.Equal(["second", "user/42: сессия"], reopened.List().ToArray());
            var loaded = reopened.Load("user/42: сессия");
            Assert.NotNull(loaded);
            Assert.Equal(ContextHashing.ContextHash(context), ContextHashing.ContextHash(loaded!));
            Assert.Equal("ok", loaded.Require<Answer>("answer:1").Data.Text);
            Assert.Null(reopened.Load("missing"));

            // Saving again replaces the snapshot.
            var changed = new Context();
            changed.Create(new Seed("changed"), "seed");
            reopened.Save("second", changed);
            Assert.Equal("changed", reopened.Load("second")!.Require<Seed>("seed").Data.Text);

            Assert.True(reopened.Delete("second"));
            Assert.False(reopened.Delete("second"));
            Assert.Equal(["user/42: сессия"], reopened.List().ToArray());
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
    public async Task SqliteSessionStore_Appends_Deltas_And_Compacts_Snapshot()
    {
        var directory = Path.Combine(Path.GetTempPath(), "reactifact-sqlite-delta", Guid.NewGuid().ToString("N"));
        var database = Path.Combine(directory, "sessions.db");
        try
        {
            var store = new SqliteSessionStore(database, compactEvery: 3);
            Assert.Equal(3, store.CompactEvery);
            var context = new Context();
            context.Create(new Seed("delta"), "seed");
            context.ApplyPatch(new Patch().Create(new Answer("a1"), "answer:1"));
            await store.SaveAsync("s", context);
            Assert.Equal(0, await LogCount(database));
            context.ApplyPatch(new Patch().Create(new Answer("a2"), "answer:2"));
            await store.SaveAsync("s", context);
            Assert.Equal(1, await LogCount(database));
            var loaded = await store.LoadAsync("s");
            Assert.NotNull(loaded);
            Assert.Equal("a2", loaded!.Require<Answer>("answer:2").Data.Text);
            context.ApplyPatch(new Patch().Create(new Answer("a3"), "answer:3"));
            await store.SaveAsync("s", context);
            Assert.Equal(2, await LogCount(database));
            context.ApplyPatch(new Patch().Create(new Answer("a4"), "answer:4"));
            await store.SaveAsync("s", context);
            Assert.Equal(0, await LogCount(database));

            var reopened = new SqliteSessionStore(database);
            var (final, revision) = await reopened.LoadVersionedAsync("s");
            Assert.NotNull(final);
            Assert.Equal(4, revision);
            Assert.Equal("a4", final!.Require<Answer>("answer:4").Data.Text);
            Assert.Equal(4, final.Version);
            Assert.Equal(ContextHashing.ContextHash(context), ContextHashing.ContextHash(final));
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

    private static async Task<long> LogCount(string database)
    {
        await using var connection = new SqliteConnection($"Data Source={database}");
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM reactifact_session_log;";
        return Convert.ToInt64(await command.ExecuteScalarAsync());
    }

    [Fact]
    public async Task SqliteSessionStore_Supports_Async_Contract_And_Revisions()
    {
        var directory = Path.Combine(Path.GetTempPath(), "reactifact-sqlite-async", Guid.NewGuid().ToString("N"));
        var database = Path.Combine(directory, "sessions.db");
        try
        {
            var store = new SqliteSessionStore(database);
            var context = new Context();
            context.Create(new Seed("async"), "seed");
            var (saved, revision) = await store.TrySaveAsync("s", context, null);
            Assert.True(saved);
            Assert.Equal(1, revision);
            var (loaded, loadedRevision) = await store.LoadVersionedAsync("s");
            Assert.NotNull(loaded);
            Assert.Equal(1, loadedRevision);
            Assert.Equal((false, 0L), await store.TrySaveAsync("s", context, 0));
            Assert.Equal((true, 2L), await store.TrySaveAsync("s", context, 1));
            Assert.Contains("s", await store.ListAsync());
            Assert.True(await store.DeleteAsync("s"));
            Assert.False(await store.DeleteAsync("s"));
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
    public async Task SqliteTraceStore_Persists_Traces_In_Save_Order()
    {
        var directory = Path.Combine(Path.GetTempPath(), "reactifact-sqlite-tests", Guid.NewGuid().ToString("N"));
        var database = Path.Combine(directory, "traces.db");
        try
        {
            var flow = new Flow("sqlite-trace");
            var seed = flow.Input<Seed>();
            var answer = flow.Node<Answer>(
                "answer",
                ctx => new Answer(ctx.Value<Seed>(seed).Text),
                Inputs.Of(("seed", seed)));
            flow.Output(answer);
            var store = new SqliteTraceStore(database);
            var app = flow.BuildApplication(new RunConfig { Traces = true, TraceStore = store });

            var first = await app.RunAsync(new Seed("one"));
            var second = await app.RunAsync(new Seed("two"));

            var reopened = new SqliteTraceStore(database);
            var latest = reopened.Latest();
            Assert.NotNull(latest);
            Assert.Equal(second.Trace!.Id, latest!.Id);
            Assert.Equal(first.Trace!.Id, reopened.Get(first.Trace.Id)!.Id);
            Assert.Equal([first.Trace.Id, second.Trace.Id],
                reopened.List().Select(trace => trace.Id).ToArray());
            Assert.Equal("answer", Assert.Single(latest.Spans).Node);
            Assert.Equal(second.Hash, latest.Hash);

            reopened.Clear();
            Assert.Null(reopened.Latest());
            Assert.Empty(reopened.List());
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
}
