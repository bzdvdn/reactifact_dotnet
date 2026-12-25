using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Reactifact;
using Reactifact.AspNetCore;
using Reactifact.Sqlite;

namespace Reactifact.Tests;

[Trait("Category", "Stress")]
public class StressTests
{
    private sealed record RunSeed(int Id);
    private sealed record RunAnswer(string Text);
    private sealed record Prompt(string Text);
    private sealed record Reply(string Text);

    [Fact]
    public async Task Parallel_Runs_On_Shared_Application_Keep_Budget_Usage_And_Output_Isolated()
    {
        var resources = new RuntimeResources();
        var flow = new Flow("stress-runs");
        var seed = flow.Input<RunSeed>();
        var answer = flow.Node<RunAnswer>(
            "answer",
            async ctx =>
            {
                var id = ctx.Value<RunSeed>(seed).Id;
                var tracker = ctx.Resources.UsageTracker ?? throw new InvalidOperationException("no tracker");
                var budget = ctx.Resources.Budget ?? throw new InvalidOperationException("no budget");
                await Task.Yield();
                await Task.Delay(id % 5, ctx.CancellationToken);
                tracker.Record(id, 0, 0, 1);
                var observed = tracker.PromptTokens;
                if (observed != id)
                {
                    throw new InvalidOperationException($"usage leaked: expected {id}, got {observed}");
                }
                return new RunAnswer($"{id}:{budget.MaxTokens}");
            },
            Inputs.Of(("seed", seed)));
        flow.Output(answer);
        var app = flow.BuildApplication(new RunConfig { Resources = resources, MaxConcurrency = 4 });

        var runs = Enumerable.Range(1, 64).Select(id =>
            app.RunAsync(new RunSeed(id), new Budget { MaxTokens = 100_000 + id }));
        var results = await Task.WhenAll(runs).WaitAsync(TimeSpan.FromSeconds(30));

        foreach (var (result, id) in results.Select((result, index) => (result, index + 1)))
        {
            Assert.Equal(id, result.PromptTokens);
            Assert.Equal($"{id}:{100_000 + id}", result.Require<RunAnswer>().Data.Text);
        }
        Assert.Null(resources.UsageTracker);
        Assert.Null(resources.Budget);
    }

    [Fact]
    public async Task Parallel_Chat_Sessions_Keep_Histories_Isolated_And_Release_Gates()
    {
        var store = new InMemorySessionStore();
        var flow = new Flow("stress-chat-sessions");
        var prompt = flow.Input<Prompt>();
        var reply = flow.Node<Reply>(
            "reply",
            async ctx =>
            {
                await Task.Yield();
                return new Reply(ctx.Value<Prompt>(prompt).Text.ToUpperInvariant());
            },
            Inputs.Of(("prompt", prompt)));
        flow.Output(reply);
        var chat = new Chat(flow.BuildApplication(), new ChatConfig
        {
            Store = store,
            SeedFactory = (message, _) => new Prompt(message),
            ReplyFactory = result => result.Require<Reply>().Data.Text,
        });

        var sessions = Enumerable.Range(0, 24).Select(async session =>
        {
            for (var turn = 0; turn < 5; turn++)
            {
                var message = $"s{session}-t{turn}";
                var result = await chat.InvokeAsync(message, $"session-{session}");
                Assert.Equal(message.ToUpperInvariant(), result.Reply);
            }
        });
        await Task.WhenAll(sessions).WaitAsync(TimeSpan.FromSeconds(30));

        for (var session = 0; session < 24; session++)
        {
            var context = store.Load($"session-{session}");
            Assert.NotNull(context);
            Assert.Equal(5, context!.List<Prompt>().Count);
            Assert.Equal(5, context.List<Reply>().Count);
            Assert.All(context.List<Prompt>(), artifact =>
                Assert.StartsWith($"s{session}-", artifact.Data.Text, StringComparison.Ordinal));
        }
        var field = typeof(Chat).GetField("_locks", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var registry = field.GetValue(chat)!;
        var count = (int)registry.GetType().GetProperty("Count")!.GetValue(registry)!;
        Assert.Equal(0, count);
    }

    [Fact]
    public async Task Parallel_Chat_Turns_On_One_Session_Are_Serialized_Without_Loss()
    {
        var store = new InMemorySessionStore();
        var flow = new Flow("stress-chat-one");
        var prompt = flow.Input<Prompt>();
        var reply = flow.Node<Reply>(
            "reply",
            async ctx =>
            {
                await Task.Delay(1, ctx.CancellationToken);
                return new Reply(ctx.Value<Prompt>(prompt).Text);
            },
            Inputs.Of(("prompt", prompt)));
        flow.Output(reply);
        var chat = new Chat(flow.BuildApplication(), new ChatConfig
        {
            Store = store,
            SeedFactory = (message, _) => new Prompt(message),
            ReplyFactory = result => result.Require<Reply>().Data.Text,
        });

        var turns = Enumerable.Range(0, 16).Select(async id =>
        {
            var message = $"turn-{id}";
            var result = await chat.InvokeAsync(message, "shared-session");
            Assert.Equal(message, result.Reply);
        });
        await Task.WhenAll(turns).WaitAsync(TimeSpan.FromSeconds(30));

        var context = store.Load("shared-session");
        Assert.NotNull(context);
        Assert.Equal(16, context!.List<Prompt>().Count);
        Assert.Equal(16, context.List<Reply>().Count);
        var persisted = context.List<Prompt>().Select(artifact => artifact.Data.Text).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(Enumerable.Range(0, 16).Select(id => $"turn-{id}").Order(StringComparer.Ordinal).ToArray(), persisted);
    }

    [Fact]
    public async Task Concurrent_First_Save_Race_Has_Exactly_One_Winner_For_Builtin_Stores()
    {
        var context = new Context();
        context.Create(new Prompt("race"), "seed");

        var memory = new InMemorySessionStore();
        var memoryResults = await Task.WhenAll(Enumerable.Range(0, 32).Select(_ =>
            memory.TrySaveAsync("race", context, null).AsTask())).WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(1, memoryResults.Count(result => result.Saved));
        Assert.Equal(1, memory.LoadVersioned("race", out var memoryRevision) is not null ? memoryRevision : 0);

        var directory = Path.Combine(Path.GetTempPath(), "reactifact-stress-file-" + Guid.NewGuid().ToString("N"));
        var database = Path.Combine(directory, "sessions.db");
        try
        {
            var fileResults = await Task.WhenAll(Enumerable.Range(0, 24).Select(_ => Task.Run(async () =>
            {
                var store = new FileSessionStore(directory);
                return (await store.TrySaveAsync("race", context, null)).Saved;
            }))).WaitAsync(TimeSpan.FromSeconds(30));
            Assert.Equal(1, fileResults.Count(saved => saved));

            var sqliteStores = Enumerable.Range(0, 4).Select(_ => new SqliteSessionStore(database)).ToArray();
            var sqliteResults = await Task.WhenAll(Enumerable.Range(0, 32).Select(index =>
                Task.Run(async () =>
                {
                    var store = sqliteStores[index % sqliteStores.Length];
                    return (await store.TrySaveAsync("race", context, null)).Saved;
                }))).WaitAsync(TimeSpan.FromSeconds(30));
            Assert.Equal(1, sqliteResults.Count(saved => saved));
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
    public async Task Concurrent_Trace_Store_Writes_Respect_Retention_And_Are_Thread_Safe()
    {
        var store = new InMemoryTraceStore(128);
        var saves = Enumerable.Range(0, 512).Select(index => Task.Run(async () =>
        {
            await Task.Yield();
            store.Save(new RunTrace
            {
                Id = $"trace:{index}",
                Flow = "stress",
                OwnerId = index % 2 == 0 ? "alice" : "bob",
            });
        }));
        await Task.WhenAll(saves).WaitAsync(TimeSpan.FromSeconds(30));

        var traces = store.List();
        Assert.Equal(128, traces.Count);
        Assert.Equal(traces.Count, traces.Select(trace => trace.Id).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(traces[^1].Id, store.Latest()!.Id);
    }

    [Fact]
    public async Task Concurrent_Http_Run_Requests_Return_Matching_Responses()
    {
        var flow = new Flow("stress-http");
        var prompt = flow.Input<Prompt>();
        var reply = flow.Node<Reply>(
            "reply",
            ctx => new Reply(ctx.Value<Prompt>(prompt).Text.ToUpperInvariant()),
            Inputs.Of(("prompt", prompt)));
        flow.Output(reply);
        var traces = new InMemoryTraceStore(1000);
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var web = builder.Build();
        web.MapReactifact(flow.BuildApplication(), options =>
        {
            options.TraceStore = traces;
            options.IncludeTrace = false;
        });
        await web.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(web.Urls.First()) };

        var requests = Enumerable.Range(0, 32).Select(async index =>
        {
            var text = $"request-{index}";
            using var response = await client.PostAsync("/run", new StringContent(
                JsonSerializer.Serialize(new { text }),
                Encoding.UTF8,
                new MediaTypeHeaderValue("application/json")));
            Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);
            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            var answer = document.RootElement.GetProperty("artifacts").EnumerateArray()
                .Single(artifact => artifact.GetProperty("type").GetString()!.EndsWith("Reply", StringComparison.Ordinal));
            Assert.Equal(text.ToUpperInvariant(), answer.GetProperty("data").GetProperty("text").GetString());
        });
        await Task.WhenAll(requests).WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(32, traces.List().Count);
    }
}
