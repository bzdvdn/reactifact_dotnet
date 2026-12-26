using System.Diagnostics;
using Reactifact;
using Reactifact.Knowledge;
using Reactifact.Sqlite;

namespace Reactifact.Tests;

public class AsyncFirstTests
{
    private sealed record Prompt(string Text);
    private sealed record Answer(string Text);

    private sealed class AsyncOnlyKeyValueStore : IAsyncKeyValueStore
    {
        private readonly Dictionary<string, string> _values = new(StringComparer.Ordinal);

        public int AsyncCalls { get; private set; }

        public string? Get(string key) => throw new InvalidOperationException("sync Get called");
        public void Set(string key, string value) => throw new InvalidOperationException("sync Set called");
        public bool Delete(string key) => throw new InvalidOperationException("sync Delete called");
        public IReadOnlyList<string> Keys() => throw new InvalidOperationException("sync Keys called");

        public ValueTask<string?> GetAsync(string key, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            AsyncCalls++;
            return ValueTask.FromResult(_values.TryGetValue(key, out var value) ? value : null);
        }

        public ValueTask SetAsync(string key, string value, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            AsyncCalls++;
            _values[key] = value;
            return ValueTask.CompletedTask;
        }

        public ValueTask<bool> DeleteAsync(string key, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            AsyncCalls++;
            return ValueTask.FromResult(_values.Remove(key));
        }

        public ValueTask<IReadOnlyList<string>> KeysAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            AsyncCalls++;
            return ValueTask.FromResult<IReadOnlyList<string>>(
                _values.Keys.OrderBy(key => key, StringComparer.Ordinal).ToArray());
        }
    }

    private sealed class AsyncOnlyTraceStore : IAsyncTraceStore
    {
        private readonly List<RunTrace> _traces = [];

        public void Save(RunTrace trace) => throw new InvalidOperationException("sync Save called");
        public RunTrace? Latest() => throw new InvalidOperationException("sync Latest called");
        public RunTrace? Get(string id) => throw new InvalidOperationException("sync Get called");
        public IReadOnlyList<RunTrace> List() => throw new InvalidOperationException("sync List called");
        public void Clear() => throw new InvalidOperationException("sync Clear called");

        public ValueTask SaveAsync(RunTrace trace, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _traces.Add(trace);
            return ValueTask.CompletedTask;
        }

        public ValueTask<RunTrace?> LatestAsync(CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(_traces.LastOrDefault());

        public ValueTask<RunTrace?> GetAsync(string id, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(_traces.LastOrDefault(trace => trace.Id == id));

        public ValueTask<IReadOnlyList<RunTrace>> ListAsync(CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<IReadOnlyList<RunTrace>>(_traces.ToArray());

        public ValueTask ClearAsync(CancellationToken cancellationToken = default)
        {
            _traces.Clear();
            return ValueTask.CompletedTask;
        }

        internal void Seed(RunTrace trace) => _traces.Add(trace);
    }

    private sealed class SyncOnlyTraceStore : ITraceStore
    {
        public List<RunTrace> Traces { get; } = [];

        public void Save(RunTrace trace) => Traces.Add(trace);
        public RunTrace? Latest() => Traces.LastOrDefault();
        public RunTrace? Get(string id) => Traces.LastOrDefault(trace => trace.Id == id);
        public IReadOnlyList<RunTrace> List() => Traces.ToArray();
        public void Clear() => Traces.Clear();
    }

    [Fact]
    public async Task MemoryStore_Async_Path_Does_Not_Call_Sync_Backend_Methods()
    {
        var backend = new AsyncOnlyKeyValueStore();
        var store = new MemoryStore(backend, "tenant");

        var written = await store.PutAsync("k", new Dictionary<string, object?> { ["v"] = 1 }, text: "hello world");
        Assert.Equal("k", written.Key);
        Assert.Equal("hello world", (await store.GetAsync("k"))!.Text);
        var remembered = await store.RememberAsync("remember this fact");
        Assert.Equal("remember this fact", remembered.Text);
        Assert.Equal(2, (await store.ListAsync()).Count);
        var hits = await store.SearchAsync("hello", k: 1);
        Assert.Single(hits);
        Assert.True(await store.DeleteAsync("k"));
        Assert.False(await store.DeleteAsync("k"));
        Assert.True(await store.ForgetAsync() > 0);
        Assert.Empty(await store.ListAsync());
        Assert.True(backend.AsyncCalls > 0);
    }

    [Fact]
    public async Task MemoryStore_Async_Path_Works_With_Sync_Only_Backend()
    {
        var store = new MemoryStore(new InMemoryKeyValueStore(), "legacy");
        await store.RememberAsync("fallback works");
        var hits = await store.SearchAsync("fallback");
        Assert.Single(hits);
        Assert.Equal(1, await store.ForgetAsync());
    }

    [Fact]
    public async Task FileKeyValueStore_Serializes_Concurrent_Async_Writes_And_Persists()
    {
        var directory = Path.Combine(Path.GetTempPath(), "reactifact-kv-async", Guid.NewGuid().ToString("N"));
        var path = Path.Combine(directory, "state.json");
        try
        {
            var store = new FileKeyValueStore(path);
            await Task.WhenAll(Enumerable.Range(0, 24)
                .Select(index => store.SetAsync($"key-{index}", $"value-{index}").AsTask()));

            for (var index = 0; index < 24; index++)
            {
                Assert.Equal($"value-{index}", await store.GetAsync($"key-{index}"));
            }
            var reopened = new FileKeyValueStore(path);
            Assert.Equal(24, (await reopened.KeysAsync()).Count);
            Assert.Equal("value-7", await reopened.GetAsync("key-7"));
            Assert.True(await reopened.DeleteAsync("key-7"));
            Assert.Null(await reopened.GetAsync("key-7"));
            Assert.False(await reopened.DeleteAsync("key-7"));
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    public async Task Async_Checkpoint_And_KeyValue_Contracts_Roundtrip()
    {
        var directory = Path.Combine(Path.GetTempPath(), "reactifact-checkpoint-async", Guid.NewGuid().ToString("N"));
        var path = Path.Combine(directory, "context.json");
        var kvPath = Path.Combine(directory, "kv.json");
        try
        {
            var context = new Context();
            context.Create(new Prompt("one"), "prompt:1");
            context.ApplyPatch(new Patch().Create(new Answer("one"), "answer:1"));
            await ContextSerializer.SaveFileAsync(context, path);
            var loaded = await ContextSerializer.LoadFileAsync(path);
            Assert.Equal(ContextHashing.ContextHash(context), ContextHashing.ContextHash(loaded));

            var kv = new FileKeyValueStore(kvPath);
            await kv.SetAsync("k", "v");
            Assert.Equal("v", await kv.GetAsync("k"));
            Assert.Equal(["k"], await kv.KeysAsync());
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    public async Task SessionStore_Async_Helpers_Expose_Checkpoints_LoadAt_And_Fork()
    {
        var store = new InMemorySessionStore();
        var context = new Context();
        context.Create(new Prompt("seed"), "prompt:seed");
        context.ApplyPatch(new Patch().Create(new Answer("one"), "answer:1"));
        context.ApplyPatch(new Patch().Update("answer:1", new Answer("two")));
        await store.SaveAsync("source", context);

        var checkpoints = await store.CheckpointsAsync("source");
        Assert.Equal(2, checkpoints.Count);
        var atOne = await store.LoadAtAsync("source", 1);
        Assert.Equal("one", atOne!.Require<Answer>("answer:1").Data.Text);
        var atCheckpoint = await store.LoadAtAsync("source", checkpoints[1]);
        Assert.Equal("two", atCheckpoint!.Require<Answer>("answer:1").Data.Text);

        var forked = await store.ForkAsync("source", "fork", atVersion: 1);
        Assert.Equal("one", forked.Require<Answer>("answer:1").Data.Text);
        Assert.Equal("one", (await store.LoadAsync("fork"))!.Require<Answer>("answer:1").Data.Text);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => store.ForkAsync("source", "fork").AsTask());
        Assert.Contains("already exists", error.Message);
        await store.ForkAsync("source", "fork", atCheckpoint: checkpoints[1], overwrite: true);
        Assert.Equal("two", (await store.LoadAsync("fork"))!.Require<Answer>("answer:1").Data.Text);
        await Assert.ThrowsAsync<KeyNotFoundException>(
            () => store.CheckpointsAsync("missing").AsTask());
    }

    [Fact]
    public async Task OnlineEvaluator_Uses_Async_Trace_Store_Without_Sync_Methods()
    {
        var store = new AsyncOnlyTraceStore();
        store.Seed(new RunTrace
        {
            Id = "trace:1",
            Flow = "eval",
            Outcome = RunOutcome.Completed,
            Spans = [new NodeSpan { Node = "answer", Succeeded = true }],
        });
        var evaluator = new OnlineEvaluator(store, new OnlineEvalConfig
        {
            Evaluators = [new OnlineEvalMetric("ok", _ => 1.0)],
            Annotate = false,
            Strategy = "head",
            SampleRate = 1.0,
        });

        var report = await evaluator.RunOnceAsync();

        Assert.Equal(1, report.Sampled);
        Assert.Equal(1, report.Evaluated);
        Assert.Equal(0, report.Failed);
    }

    [Fact]
    public async Task TraceStore_Extensions_Offload_Sync_Only_Store()
    {
        var store = new SyncOnlyTraceStore();
        var trace = new RunTrace { Id = "trace:sync", Flow = "sync", Outcome = RunOutcome.Completed };
        await store.SaveAsync(trace);
        Assert.Equal("trace:sync", (await store.LatestAsync())!.Id);
        Assert.Equal("trace:sync", (await store.GetAsync("trace:sync"))!.Id);
        Assert.Single(await store.ListAsync());
        await store.ClearAsync();
        Assert.Empty(await store.ListAsync());
    }

    [Fact]
    public async Task SqliteTraceStore_Async_Query_And_Review_Methods_Roundtrip()
    {
        var directory = Path.Combine(Path.GetTempPath(), "reactifact-sqlite-trace-async", Guid.NewGuid().ToString("N"));
        var database = Path.Combine(directory, "traces.db");
        try
        {
            var store = new SqliteTraceStore(database, maxTraces: 10);
            await store.SaveAsync(new RunTrace { Id = "trace:1", Flow = "a", Outcome = RunOutcome.Completed });
            await store.SaveAsync(new RunTrace { Id = "trace:2", Flow = "b", Outcome = RunOutcome.Error });

            Assert.Equal("trace:2", (await store.LatestAsync())!.Id);
            Assert.Equal("trace:1", (await store.GetAsync("trace:1"))!.Id);
            Assert.Equal(2, (await store.ListAsync()).Count);
            var page = await store.QueryAsync(new TraceQuery { Outcome = "error" });
            Assert.Equal(1, page.Total);
            Assert.Equal("trace:2", page.Items[0].Id);

            Assert.Equal(1, await store.TagRunsAsync(["trace:1"], "reviewed", "note", "#fff"));
            Assert.Single(await store.ListTagsAsync());
            Assert.Single(await store.AnnotationsAsync("trace:1"));
            await store.SetTagColorAsync("reviewed", "#000");
            await store.RenameTagAsync("reviewed", "checked");
            Assert.Equal("checked", (await store.AnnotationsAsync("trace:1"))[0].Tag);
            Assert.Equal(1, await store.UntagRunsAsync(["trace:1"], "checked"));
            await store.DeleteTagAsync("checked");
            Assert.Empty(await store.ListTagsAsync());
            await store.ClearAsync();
            Assert.Empty(await store.ListAsync());
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    public async Task Concurrent_Sqlite_Session_Writes_Across_Different_Sessions_Succeed()
    {
        var directory = Path.Combine(Path.GetTempPath(), "reactifact-sqlite-parallel", Guid.NewGuid().ToString("N"));
        var database = Path.Combine(directory, "sessions.db");
        try
        {
            var store = new SqliteSessionStore(database);
            await Task.WhenAll(Enumerable.Range(0, 24).Select(index => Task.Run(async () =>
            {
                var context = new Context();
                context.Create(new Prompt($"p-{index}"), "prompt");
                await store.SaveAsync($"session-{index}", context);
                var loaded = await store.LoadAsync($"session-{index}");
                Assert.Equal($"p-{index}", loaded!.Require<Prompt>("prompt").Data.Text);
            }))).WaitAsync(TimeSpan.FromSeconds(30));
            Assert.Equal(24, (await store.ListAsync()).Count);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    public void Chat_Sync_Wrappers_Degrade_To_Async()
    {
        var flow = new Flow("sync-chat");
        var prompt = flow.Input<Prompt>();
        var answer = flow.Node<Answer>(
            "answer",
            ctx => new Answer(ctx.Value<Prompt>(prompt).Text.ToUpperInvariant()),
            Inputs.Of(("prompt", prompt)));
        flow.Output(answer);
        var store = new InMemorySessionStore();
        var chat = new Chat(flow.BuildApplication(), new ChatConfig
        {
            Store = store,
            SeedFactory = (message, _) => new Prompt(message),
            ReplyFactory = result => result.Require<Answer>().Data.Text,
        });

        var result = chat.Invoke("hello", "sync-session");
        Assert.Equal("HELLO", result.Reply);
        var history = Assert.IsType<Dictionary<string, object?>>(chat.History("sync-session"));
        Assert.Equal("sync-session", history["sessionId"]);
        Assert.True(chat.DeleteSession("sync-session"));
        Assert.False(chat.DeleteSession("sync-session"));
    }

    [Fact]
    public async Task Chat_Stream_Abort_Returns_After_Shutdown_Grace_When_Node_Ignores_Cancellation()
    {
        var flow = new Flow("slow-chat");
        var prompt = flow.Input<Prompt>();
        var answer = flow.Node<Answer>(
            "answer",
            async ctx =>
            {
                await Task.Delay(TimeSpan.FromSeconds(5));
                return new Answer(ctx.Value<Prompt>(prompt).Text);
            },
            Inputs.Of(("prompt", prompt)));
        flow.Output(answer);
        var chat = new Chat(flow.BuildApplication(), new ChatConfig
        {
            Store = new InMemorySessionStore(),
            SeedFactory = (message, _) => new Prompt(message),
            ReplyFactory = result => result.Require<Answer>().Data.Text,
            StreamShutdownGrace = TimeSpan.FromMilliseconds(50),
        });

        var enumerator = chat.StreamAsync("hello", "slow-session").GetAsyncEnumerator();
        Assert.True(await enumerator.MoveNextAsync());
        Assert.Equal(ChatEventKind.Session, enumerator.Current.Kind);
        var stopwatch = Stopwatch.StartNew();
        await enumerator.DisposeAsync();
        stopwatch.Stop();

        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(2),
            $"dispose took {stopwatch.Elapsed.TotalMilliseconds:F0}ms");
    }

    [Fact]
    public async Task SqliteSessionStore_Turn_Locks_Are_Per_Session()
    {
        var directory = Path.Combine(Path.GetTempPath(), "reactifact-sqlite-locks", Guid.NewGuid().ToString("N"));
        var database = Path.Combine(directory, "sessions.db");
        try
        {
            var store = new SqliteSessionStore(database);
            await using var first = await store.AcquireLockAsync("session-a")
                .AsTask().WaitAsync(TimeSpan.FromSeconds(2));
            await using var other = await store.AcquireLockAsync("session-b")
                .AsTask().WaitAsync(TimeSpan.FromSeconds(2));

            var waiting = Task.Run(async () =>
            {
                await using var same = await store.AcquireLockAsync("session-a");
                return true;
            });
            await Task.Delay(50);
            Assert.False(waiting.IsCompleted);
            await first.DisposeAsync();
            Assert.True(await waiting.WaitAsync(TimeSpan.FromSeconds(2)));
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    public async Task Chat_Abort_Does_Not_Release_Session_Lock_Until_Producer_Finishes()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var flow = new Flow("chat-abort-lock");
        var prompt = flow.Input<Prompt>();
        var answer = flow.Node<Answer>(
            "answer",
            async ctx =>
            {
                started.TrySetResult();
                await release.Task.ConfigureAwait(false);
                return new Answer(ctx.Value<Prompt>(prompt).Text);
            },
            Inputs.Of(("prompt", prompt)));
        flow.Output(answer);
        var chat = new Chat(flow.BuildApplication(), new ChatConfig
        {
            Store = new InMemorySessionStore(),
            SeedFactory = (message, _) => new Prompt(message),
            ReplyFactory = result => result.Require<Answer>().Data.Text,
            StreamShutdownGrace = TimeSpan.FromMilliseconds(20),
        });

        var enumerator = chat.StreamAsync("first", "shared-session").GetAsyncEnumerator();
        Assert.True(await enumerator.MoveNextAsync());
        await started.Task.WaitAsync(TimeSpan.FromSeconds(2));
        await enumerator.DisposeAsync();

        var second = chat.InvokeAsync("second", "shared-session");
        await Task.Delay(100);
        Assert.False(second.IsCompleted, "the aborted producer still owns the session lock");
        release.TrySetResult();
        var result = await second.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal("second", result.Reply);
    }

    [Fact]
    public async Task RuntimeResources_Concurrent_Registration_And_Extras_Are_Safe()
    {
        var resources = new RuntimeResources();
        await Task.WhenAll(Enumerable.Range(0, 64).Select(index => Task.Run(() =>
        {
            resources.Set($"extra-{index}", index);
            var key = new ResourceKey<object>($"key-{index}");
            resources.Register(key, key);
            Assert.Same(key, resources.Get(key));
            Assert.Equal(index, resources.Get($"extra-{index}"));
            _ = resources.Values();
            _ = resources.Registered;
        }))).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(64, resources.Values().Count);
    }

    [Fact]
    public async Task Trace_Delete_And_Knowledge_Async_Stores_Roundtrip()
    {
        var directory = Path.Combine(Path.GetTempPath(), "reactifact-async-stores", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var traceStore = new SqliteTraceStore(Path.Combine(directory, "traces.db"));
            await traceStore.SaveAsync(new RunTrace
            {
                Id = "trace:delete",
                Flow = "delete",
                Outcome = RunOutcome.Completed,
            });
            Assert.True(await traceStore.DeleteAsync("trace:delete"));
            Assert.Null(await traceStore.GetAsync("trace:delete"));
            Assert.False(await traceStore.DeleteAsync("trace:delete"));

            var docPath = Path.Combine(directory, "state.json");
            var docs = await JsonDocStore.OpenAsync(docPath);
            await docs.CommitAsync("docs", "sig", new Dictionary<string, DocEntry>
            {
                ["a.md"] = new DocEntry("hash-a", "listing-a"),
            });
            await docs.SaveAsync();
            Assert.Equal("hash-a", (await docs.EntryAsync("docs", "sig", "a.md"))!.Content);
            await docs.RecordRunAsync("docs", new RunRecord
            {
                At = DateTimeOffset.UtcNow.ToString("O"),
                Ok = true,
                Documents = 1,
            });
            var reopened = await JsonDocStore.OpenAsync(docPath);
            Assert.Equal("hash-a", (await reopened.EntryAsync("docs", "sig", "a.md"))!.Content);
            Assert.Single(reopened.Runs("docs"));

            var cachePath = Path.Combine(directory, "embeddings.json");
            var cache = new FileEmbeddingCache(cachePath);
            await cache.SetAsync("key", new[] { 1f, 2f, 3f });
            var reopenedCache = new FileEmbeddingCache(cachePath);
            Assert.Equal(new[] { 1f, 2f, 3f }, (await reopenedCache.GetAsync("key"))!.ToArray());
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    public async Task Budget_And_RunConfig_Validate_Invalid_Limits_Early()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new Budget { MaxDuration = TimeSpan.FromMilliseconds(-1) }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new Budget { MaxCost = double.NaN }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new RunConfig { MaxConcurrency = 0 }.Validate());
        var flow = new Flow("validate");
        var input = flow.Input<Prompt>();
        flow.Output(flow.Node<Answer>("answer", ctx => new Answer(ctx.Value<Prompt>(input).Text),
            Inputs.Of(("prompt", input))));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            flow.BuildApplication(new RunConfig { TraceSaveTimeout = TimeSpan.FromSeconds(-1) }));
        var app = flow.BuildApplication();
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            app.RunAsync(new Prompt("x"), new Budget { MaxTokens = -1 }));
    }

    [Fact]
    public void RuntimeResources_Freeze_Prevents_Late_Mutations()
    {
        var resources = new RuntimeResources();
        var flow = new Flow("freeze");
        var input = flow.Input<Prompt>();
        flow.Output(flow.Node<Answer>("answer", ctx => new Answer(ctx.Value<Prompt>(input).Text),
            Inputs.Of(("prompt", input))));
        var app = flow.BuildApplication(new RunConfig { Resources = resources });

        Assert.True(resources.IsFrozen);
        Assert.Throws<InvalidOperationException>(() => resources.Register<Prompt>(new Prompt("late")));
        Assert.Throws<InvalidOperationException>(() => resources.Set("late", 1));
        Assert.Throws<InvalidOperationException>(() => resources.Redactor = new RegexRedactor());
        Assert.Throws<InvalidOperationException>(() => resources.Principal = new Principal("late"));

        var copy = resources.WithOverride<Prompt>(new Prompt("override"));
        Assert.False(copy.IsFrozen);
        copy.Register<Prompt>(new Prompt("copy"));
        Assert.True(app.Run(new Prompt("ok")).Require<Answer>().Data.Text == "ok");
    }
}
