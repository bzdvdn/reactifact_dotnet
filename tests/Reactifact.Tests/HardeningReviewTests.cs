using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Reactifact;
using Reactifact.AspNetCore;
using Reactifact.Sqlite;

namespace Reactifact.Tests;

public class RuntimeIsolationTests
{
    private sealed record Seed(string Text);
    private sealed record Answer(string Text);
    private sealed record Target(string Text);

    [Fact]
    public async Task Concurrent_Runs_On_Shared_Application_Isolate_Budget_And_Usage()
    {
        var resources = new RuntimeResources();
        var flow = new Flow("isolation");
        var seed = flow.Input<Seed>();
        var entered = 0;
        var bothEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var seen = new ConcurrentBag<(string Name, UsageTracker Tracker, Budget Budget)>();
        var answer = flow.Node<Answer>(
            "answer",
            async ctx =>
            {
                var text = ctx.Value<Seed>(seed).Text;
                var tracker = ctx.Resources.UsageTracker ?? throw new InvalidOperationException("missing tracker");
                var budget = ctx.Resources.Budget ?? throw new InvalidOperationException("missing budget");
                seen.Add((text, tracker, budget));
                tracker.Record(text == "a" ? 11 : 22, 0, 0, 1);
                if (Interlocked.Increment(ref entered) == 2)
                {
                    bothEntered.TrySetResult();
                }
                await release.Task.WaitAsync(ctx.CancellationToken);
                return new Answer(text);
            },
            Inputs.Of(("seed", seed)));
        flow.Output(answer);
        var app = flow.BuildApplication(new RunConfig { Resources = resources });

        var runA = app.RunAsync(new Seed("a"), new Budget { MaxTokens = 111 });
        var runB = app.RunAsync(new Seed("b"), new Budget { MaxTokens = 222 });
        await bothEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        release.SetResult();
        var resultA = await runA.WaitAsync(TimeSpan.FromSeconds(5));
        var resultB = await runB.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(2, seen.Count);
        Assert.NotSame(seen.Single(item => item.Name == "a").Tracker, seen.Single(item => item.Name == "b").Tracker);
        Assert.Equal(111, seen.Single(item => item.Name == "a").Budget.MaxTokens);
        Assert.Equal(222, seen.Single(item => item.Name == "b").Budget.MaxTokens);
        Assert.Equal(11, resultA.PromptTokens);
        Assert.Equal(22, resultB.PromptTokens);
        Assert.Null(resources.UsageTracker);
        Assert.Null(resources.Budget);
    }

    [Fact]
    public async Task Node_Cannot_Cast_ReadOnly_Context_Back_To_Mutable_Context()
    {
        var flow = new Flow("readonly-view");
        var seed = flow.Input<Seed>();
        var answer = flow.Node<Answer>(
            "answer",
            ctx =>
            {
                Assert.IsNotType<Context>(ctx.Context);
                Assert.False(ctx.Context is Context);
                return new Answer(ctx.Value<Seed>(seed).Text);
            },
            Inputs.Of(("seed", seed)));
        flow.Output(answer);

        var result = await flow.BuildApplication().RunAsync(new Seed("ok"));
        Assert.Equal("ok", result.Require<Answer>().Data.Text);
    }

    [Fact]
    public async Task Failed_Patch_In_Generation_Rolls_Back_Previous_Patches()
    {
        var flow = new Flow("atomic-generation");
        var seed = flow.Input<Seed>();
        var deleteNode = flow.Node<Target>(
            "delete",
            ctx =>
            {
                ctx.Delete("victim");
                return ctx.None;
            },
            Inputs.Of(("seed", seed)),
            priority: 0);
        var updateNode = flow.Node<Target>(
            "update",
            ctx =>
            {
                ctx.Update("victim", new Target("changed"));
                return ctx.None;
            },
            Inputs.Of(("seed", seed)),
            priority: 1);
        flow.Output(deleteNode);
        flow.Output(updateNode);
        var app = flow.BuildApplication();
        var context = new Context();
        context.Create(new Seed("go"), "seed");
        context.Create(new Target("original"), "victim");

        await Assert.ThrowsAsync<KeyNotFoundException>(() => app.RunAsync(context));

        Assert.Equal(0, context.Version);
        Assert.Empty(context.Commits);
        Assert.NotNull(context.Get("victim"));
        Assert.Equal("original", context.Require<Target>("victim").Data.Text);
    }
}

public class ContextIndexCorrectnessTests
{
    private sealed record A(string Text);
    private sealed record B(string Text);
    private sealed record Seed(string Text);

    [Fact]
    public void Provenance_Index_Stays_Consistent_Across_Link_Unlink_Patch_Clone_And_Restore()
    {
        var context = new Context();
        context.Create(new A("a"), "a");
        context.Create(new B("b"), "b");
        context.Link("a", Relations.DerivedFrom, "b");
        Assert.Single(context.Relations(sourceId: "a"));
        Assert.Single(context.Why("a"));
        Assert.Single(context.Related("a"));

        var clone = context.Clone();
        Assert.Single(clone.Relations(sourceId: "a"));
        var restored = ContextSerializer.FromJson(ContextSerializer.ToJson(clone));
        Assert.Single(restored.Relations(sourceId: "a"));

        Assert.Equal(1, context.Unlink("a"));
        Assert.Empty(context.Relations(sourceId: "a"));
        Assert.Empty(context.Why("a"));
        Assert.Empty(context.Related("a"));

        var patch = new Patch();
        patch.Link("a", Relations.SupportedBy, "b");
        context.ApplyPatch(patch);
        Assert.Single(context.Relations(sourceId: "a"));
        Assert.Single(context.Why("a", relations: [Relations.SupportedBy]));
    }
}

public class PersistenceHardeningTests
{
    private sealed record Prompt(string Text);
    private sealed record Answer(string Text);

    private static (Context Context, int Seed) NewContext(string text = "x")
    {
        var context = new Context();
        context.Create(new Prompt(text));
        return (context, 1);
    }

    [Fact]
    public void InMemory_Concurrent_Store_Rejects_Stale_Revision()
    {
        var store = new InMemorySessionStore();
        var (context, _) = NewContext();
        Assert.Null(store.LoadVersioned("s", out var missingRevision));
        Assert.Equal(0, missingRevision);
        Assert.True(store.TrySave("s", context, null, out var revision));
        Assert.Equal(1, revision);
        Assert.NotNull(store.LoadVersioned("s", out var loadedRevision));
        Assert.Equal(1, loadedRevision);

        Assert.False(store.TrySave("s", context, null, out _));
        Assert.True(store.TrySave("s", context, 1, out var next));
        Assert.Equal(2, next);
        Assert.False(store.TrySave("s", context, 1, out _));
    }

    [Fact]
    public void Sqlite_Concurrent_Store_Rejects_Stale_Revision()
    {
        var path = Path.Combine(Path.GetTempPath(), "reactifact-rev-" + Guid.NewGuid().ToString("N") + ".db");
        try
        {
            var store = new SqliteSessionStore(path);
            var (context, _) = NewContext();
            Assert.Null(store.LoadVersioned("s", out var missing));
            Assert.Equal(0, missing);
            Assert.True(store.TrySave("s", context, null, out var first));
            Assert.Equal(1, first);
            Assert.NotNull(store.LoadVersioned("s", out var loaded));
            Assert.Equal(1, loaded);
            Assert.False(store.TrySave("s", context, 0, out _));
            Assert.True(store.TrySave("s", context, 1, out var second));
            Assert.Equal(2, second);
            Assert.False(store.TrySave("s", context, 1, out _));
        }
        finally
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
    }

    [Fact]
    public async Task BuiltIn_Stores_Implement_Async_Contract()
    {
        var memory = new InMemorySessionStore();
        var (context, _) = NewContext("memory");
        Assert.Equal((true, 1L), await memory.TrySaveAsync("s", context, null));
        var (loadedMemory, memoryRevision) = await memory.LoadVersionedAsync("s");
        Assert.NotNull(loadedMemory);
        Assert.Equal(1, memoryRevision);
        Assert.Equal((false, 0L), await memory.TrySaveAsync("s", context, 0));
        Assert.Contains("s", await memory.ListAsync());
        Assert.True(await memory.DeleteAsync("s"));

        var directory = Path.Combine(Path.GetTempPath(), "reactifact-async-file-" + Guid.NewGuid().ToString("N"));
        try
        {
            var files = new FileSessionStore(directory);
            var (savedFile, fileRevision) = await files.TrySaveAsync("f", context, null);
            Assert.True(savedFile);
            Assert.NotEqual(0, fileRevision);
            var (loadedFile, loadedFileRevision) = await files.LoadVersionedAsync("f");
            Assert.NotNull(loadedFile);
            Assert.Equal(fileRevision, loadedFileRevision);
            Assert.Equal((false, 0L), await files.TrySaveAsync("f", context, 0));
            Assert.Contains("f", await files.ListAsync());
            Assert.True(await files.DeleteAsync("f"));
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
    public async Task Chat_Uses_Async_Store_Contract_When_Available()
    {
        var flow = new Flow("async-store-chat");
        var seed = flow.Input<Prompt>();
        var answer = flow.Node<Answer>(
            "answer",
            ctx => new Answer(ctx.Value<Prompt>(seed).Text.ToUpperInvariant()),
            Inputs.Of(("seed", seed)));
        flow.Output(answer);
        var chat = new Chat(flow.BuildApplication(), new ChatConfig
        {
            Store = new AsyncOnlyStore(),
            SeedFactory = (message, _) => new Prompt(message),
            ReplyFactory = result => result.Require<Answer>().Data.Text,
        });

        var turn = await chat.InvokeAsync("hello", "async-1");
        Assert.Equal("HELLO", turn.Reply);
        var history = Assert.IsType<Dictionary<string, object?>>(await chat.HistoryAsync("async-1"));
        Assert.Equal("async-1", history["sessionId"]);
        Assert.True(await chat.DeleteSessionAsync("async-1"));
    }

    private sealed class AsyncOnlyStore : IAsyncConcurrentSessionStore
    {
        private readonly InMemorySessionStore _inner = new();

        public ValueTask<Context?> LoadAsync(string sessionId, CancellationToken cancellationToken = default) =>
            _inner.LoadAsync(sessionId, cancellationToken);

        public ValueTask SaveAsync(string sessionId, Context context, CancellationToken cancellationToken = default) =>
            _inner.SaveAsync(sessionId, context, cancellationToken);

        public ValueTask<bool> DeleteAsync(string sessionId, CancellationToken cancellationToken = default) =>
            _inner.DeleteAsync(sessionId, cancellationToken);

        public ValueTask<IReadOnlyList<string>> ListAsync(CancellationToken cancellationToken = default) =>
            _inner.ListAsync(cancellationToken);

        public ValueTask<(Context? Context, long Revision)> LoadVersionedAsync(
            string sessionId, CancellationToken cancellationToken = default) =>
            _inner.LoadVersionedAsync(sessionId, cancellationToken);

        public ValueTask<(bool Saved, long Revision)> TrySaveAsync(
            string sessionId, Context context, long? expectedRevision, CancellationToken cancellationToken = default) =>
            _inner.TrySaveAsync(sessionId, context, expectedRevision, cancellationToken);

        public Context? LoadVersioned(string sessionId, out long revision) =>
            throw new NotSupportedException("sync load must not be used");

        public bool TrySave(string sessionId, Context context, long? expectedRevision, out long revision) =>
            throw new NotSupportedException("sync save must not be used");

        public void Save(string sessionId, Context context) =>
            throw new NotSupportedException("sync save must not be used");

        public Context? Load(string sessionId) =>
            throw new NotSupportedException("sync load must not be used");

        public bool Delete(string sessionId) =>
            throw new NotSupportedException("sync delete must not be used");

        public IReadOnlyList<string> List() =>
            throw new NotSupportedException("sync list must not be used");
    }

    [Fact]
    public async Task Chat_Cleans_Up_Per_Session_Gates()
    {
        var flow = new Flow("cleanup");
        var seed = flow.Input<Prompt>();
        var answer = flow.Node<Answer>(
            "answer",
            ctx => new Answer(ctx.Value<Prompt>(seed).Text),
            Inputs.Of(("seed", seed)));
        flow.Output(answer);
        var chat = new Chat(flow.BuildApplication(), new ChatConfig
        {
            Store = new InMemorySessionStore(),
            SeedFactory = (message, _) => new Prompt(message),
            ReplyFactory = result => result.Require<Answer>().Data.Text,
        });
        for (var i = 0; i < 25; i++)
        {
            await chat.InvokeAsync("hi", $"session-{i}");
        }
        var field = typeof(Chat).GetField("_locks", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var registry = field.GetValue(chat)!;
        var count = (int)registry.GetType().GetProperty("Count")!.GetValue(registry)!;
        Assert.Equal(0, count);
    }

    [Fact]
    public async Task Chat_Uses_Concurrent_Store_And_Reports_Conflict_Without_Overwriting()
    {
        var store = new ConflictingStore();
        var flow = new Flow("conflict");
        var seed = flow.Input<Prompt>();
        var answer = flow.Node<Answer>(
            "answer",
            ctx => new Answer(ctx.Value<Prompt>(seed).Text),
            Inputs.Of(("seed", seed)));
        flow.Output(answer);
        var chat = new Chat(flow.BuildApplication(), new ChatConfig
        {
            Store = store,
            SeedFactory = (message, _) => new Prompt(message),
            ReplyFactory = result => result.Require<Answer>().Data.Text,
            ExposeErrorDetails = false,
        });

        var result = await chat.InvokeAsync("new", "race");

        var data = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(result.Data);
        Assert.Equal("turn_failed", data["error"]);
        Assert.Equal("newer", store.Context.Require<Prompt>(store.Context.List<Prompt>()[0].Id).Data.Text);
    }

    private sealed class ConflictingStore : IConcurrentSessionStore
    {
        private readonly InMemorySessionStore _inner = new();
        public Context Context { get; private set; } = new();

        public Context? LoadVersioned(string sessionId, out long revision)
        {
            Context = new Context();
            Context.Create(new Prompt("newer"), "newer-prompt");
            var loaded = _inner.LoadVersioned(sessionId, out revision);
            if (loaded is null)
            {
                // Simulate another writer creating the session after our load.
                var concurrent = new Context();
                concurrent.Create(new Prompt("newer"), "newer-prompt");
                _inner.Save(sessionId, concurrent);
                Context = concurrent;
            }
            return loaded;
        }

        public bool TrySave(string sessionId, Context context, long? expectedRevision, out long revision) =>
            _inner.TrySave(sessionId, context, expectedRevision, out revision);

        public void Save(string sessionId, Context context) => _inner.Save(sessionId, context);

        public Context? Load(string sessionId) => _inner.Load(sessionId);

        public bool Delete(string sessionId) => _inner.Delete(sessionId);

        public IReadOnlyList<string> List() => _inner.List();
    }
}

public class SecurityHardeningTests
{
    private sealed record HttpPrompt(string Text);
    private sealed record HttpAnswer(string Text);

    private sealed class TestAuthHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        System.Text.Encodings.Web.UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync() =>
            Task.FromResult(AuthenticateResult.NoResult());
    }

    private static Flow BuildFlow(bool throwNode = false)
    {
        var flow = new Flow("secure");
        var seed = flow.Input<HttpPrompt>();
        var answer = flow.Node<HttpAnswer>(
            "answer",
            ctx =>
            {
                if (throwNode)
                {
                    throw new InvalidOperationException("internal secret");
                }
                return new HttpAnswer(ctx.Value<HttpPrompt>(seed).Text.ToUpperInvariant());
            },
            Inputs.Of(("seed", seed)));
        flow.Output(answer);
        return flow;
    }

    private static StringContent Json(string body) =>
        new(body, Encoding.UTF8, new MediaTypeHeaderValue("application/json"));

    [Fact]
    public async Task Authorization_Services_Enable_Auth_By_Default_With_Explicit_Opt_Out()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddAuthentication("Test")
            .AddScheme<AuthenticationSchemeOptions, TestAuthHandler>("Test", _ => { });
        builder.Services.AddAuthorization();
        await using var web = builder.Build();
        web.MapReactifactDashboard(BuildFlow().BuildApplication());
        await web.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(web.Urls.First()) };
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/traces")).StatusCode);

        var builder2 = WebApplication.CreateBuilder();
        builder2.Logging.ClearProviders();
        builder2.WebHost.UseUrls("http://127.0.0.1:0");
        builder2.Services.AddAuthentication("Test")
            .AddScheme<AuthenticationSchemeOptions, TestAuthHandler>("Test", _ => { });
        builder2.Services.AddAuthorization();
        await using var web2 = builder2.Build();
        web2.MapReactifactDashboard(BuildFlow().BuildApplication(), options => options.RequireAuthorization = false);
        await web2.StartAsync();
        using var client2 = new HttpClient { BaseAddress = new Uri(web2.Urls.First()) };
        Assert.Equal(HttpStatusCode.OK, (await client2.GetAsync("/traces")).StatusCode);
    }

    [Fact]
    public async Task Http_Errors_Hide_Details_Unless_Explicitly_Enabled()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var web = builder.Build();
        web.MapReactifact(BuildFlow(throwNode: true).BuildApplication());
        await web.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(web.Urls.First()) };
        var response = await client.PostAsync("/run", Json("{\"text\":\"hi\"}"));
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("run_failed", body);
        Assert.DoesNotContain("internal secret", body);
    }

    [Fact]
    public async Task Http_Traces_Are_Redacted_By_Default()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var web = builder.Build();
        var store = new InMemoryTraceStore();
        web.MapReactifact(BuildFlow().BuildApplication(), options => options.TraceStore = store);
        await web.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(web.Urls.First()) };
        var response = await client.PostAsync("/run", Json("{\"text\":\"mail a@b.com\"}"));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var trace = document.RootElement.GetProperty("trace").GetRawText();
        Assert.DoesNotContain("a@b.com", trace);
        Assert.Contains("[REDACTED:email]", trace);
        var stored = JsonSerializer.Serialize(store.Latest(), JsonDefaults.Options);
        Assert.DoesNotContain("a@b.com", stored);
        Assert.Contains("[REDACTED:email]", stored);
    }

    [Fact]
    public void WebSource_Rejects_NonHttp_And_Local_Urls()
    {
        using var source = new WebSource();
        Assert.Throws<ArgumentException>(() => source.AddUrl("file:///etc/passwd"));
        Assert.Throws<ArgumentException>(() => source.AddUrl("http://127.0.0.1/secret"));
        Assert.Throws<ArgumentException>(() => source.AddUrl("http://localhost/secret"));
        Assert.Throws<ArgumentException>(() => source.AddUrl("http://169.254.169.254/latest/meta-data"));
        source.AddUrl("https://docs.test/page");
        Assert.Single(source.Urls);
    }
}


public class OperationalHardeningTests
{
    private sealed record Prompt(string Text);
    private sealed record Answer(string Text);

    private static Flow BuildFlow()
    {
        var flow = new Flow("ops");
        var seed = flow.Input<Prompt>();
        var answer = flow.Node<Answer>(
            "answer",
            ctx => new Answer(ctx.Value<Prompt>(seed).Text),
            Inputs.Of(("seed", seed)));
        flow.Output(answer);
        return flow;
    }

    [Fact]
    public async Task InMemoryTraceStore_Evicts_Oldest_Traces_Above_Limit()
    {
        var store = new InMemoryTraceStore(2);
        var app = BuildFlow().BuildApplication(new RunConfig { Traces = true, TraceStore = store });
        var first = await app.RunAsync(new Prompt("one"));
        var second = await app.RunAsync(new Prompt("two"));
        var third = await app.RunAsync(new Prompt("three"));

        Assert.Equal(2, store.MaxTraces);
        Assert.Equal([second.Trace!.Id, third.Trace!.Id], store.List().Select(trace => trace.Id).ToArray());
        Assert.Null(store.Get(first.Trace!.Id));
    }

    [Fact]
    public async Task Http_Rejects_Oversized_Request_Body()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var web = builder.Build();
        web.MapReactifact(BuildFlow().BuildApplication(), options => options.MaxRequestBodyBytes = 16);
        await web.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(web.Urls.First()) };
        var response = await client.PostAsync("/run", Json("{\"text\":\"this body is definitely too large\"}"));
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
    }

    private static StringContent Json(string body) =>
        new(body, Encoding.UTF8, new MediaTypeHeaderValue("application/json"));
}

public class CanonicalAndTypeRegistryTests
{
    [ArtifactType("reactifact.tests.collision")]
    private sealed record CollisionA(string Text);

    [ArtifactType("reactifact.tests.collision")]
    private sealed record CollisionB(string Text);

    [Fact]
    public void Decimal_Canonical_Hash_Ignores_Trailing_Zero_Scale()
    {
        Assert.Equal(Hashing.ContentHash(1m), Hashing.ContentHash(1.0m));
        Assert.Equal(Hashing.ContentHash(new { Value = 2.50m }), Hashing.ContentHash(new { Value = 2.5m }));
    }

    [Fact]
    public void Duplicate_Artifact_Type_Ids_Are_Rejected_Instead_Of_Silently_Colliding()
    {
        Assert.Equal("reactifact.tests.collision", ArtifactTypes.IdOf<CollisionA>());
        var error = Assert.Throws<InvalidOperationException>(() => ArtifactTypes.IdOf<CollisionB>());
        Assert.Contains("already registered", error.Message);
    }
}
