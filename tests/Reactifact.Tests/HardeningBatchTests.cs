using System.Diagnostics.Metrics;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Reactifact;
using Reactifact.AspNetCore;
using Reactifact.Knowledge;
using Reactifact.Sqlite;

namespace Reactifact.Tests;

public class HardeningBatchTests
{
    private sealed record Seed(string Text);
    private sealed record Answer(string Text);

    private static Flow BuildFlow()
    {
        var flow = new Flow("batch");
        var seed = flow.Input<Seed>();
        var answer = flow.Node<Answer>(
            "answer",
            ctx => new Answer(ctx.Value<Seed>(seed).Text),
            Inputs.Of(("seed", seed)));
        flow.Output(answer);
        return flow;
    }

    [Fact]
    public async Task Runtime_Emits_OpenTelemetry_Metrics_With_Tags()
    {
        var measurements = new List<(string Name, string Tags)>();
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, meterListener) =>
        {
            if (instrument.Meter.Name == ReactifactTelemetry.MeterName)
            {
                meterListener.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<long>((instrument, value, tags, _) =>
        {
            lock (measurements)
            {
                measurements.Add(($"{instrument.Name}:{value}", FormatTags(tags)));
            }
        });
        listener.SetMeasurementEventCallback<double>((instrument, value, tags, _) =>
        {
            lock (measurements)
            {
                measurements.Add((instrument.Name, FormatTags(tags)));
            }
        });
        listener.Start();

        var app = BuildFlow().BuildApplication();
        var result = await app.RunAsync(new Seed("go"));

        Assert.Equal("go", result.Require<Answer>().Data.Text);
        lock (measurements)
        {
            Assert.Contains(measurements, item => item.Name == "reactifact.runs:1" &&
                item.Tags.Contains("reactifact.flow=batch") && item.Tags.Contains("reactifact.outcome=completed"));
            Assert.Contains(measurements, item => item.Name == "reactifact.node.duration" &&
                item.Tags.Contains("reactifact.node=answer") && item.Tags.Contains("reactifact.succeeded=True"));
        }
    }

    private static string FormatTags(ReadOnlySpan<KeyValuePair<string, object?>> tags)
    {
        var list = new List<string>();
        foreach (var tag in tags)
        {
            list.Add($"{tag.Key}={tag.Value}");
        }
        list.Sort(StringComparer.Ordinal);
        return string.Join(";", list);
    }

    [Fact]
    public void OutboundHttpGuard_And_Knowledge_Clients_Block_Private_And_NonHttp_Targets()
    {
        Assert.Throws<ArgumentException>(() => OutboundHttpGuard.ValidateUri("file:///etc/passwd"));
        Assert.Throws<ArgumentException>(() => OutboundHttpGuard.ValidateUri("http://127.0.0.1:8080/"));
        Assert.Throws<ArgumentException>(() => OutboundHttpGuard.ValidateUri("http://localhost:8080/"));
        Assert.Throws<ArgumentException>(() => OutboundHttpGuard.ValidateUri("http://169.254.169.254/latest/meta-data"));
        Assert.Throws<ArgumentException>(() => OutboundHttpGuard.ValidateUri("http://user:pass@example.test/"));
        Assert.Equal("example.test", OutboundHttpGuard.ValidateUri("https://example.test/a").Host);
        Assert.Equal("localhost", OutboundHttpGuard.ValidateUri("http://localhost:8080", OutboundHttpPolicy.AllowLocal).Host);

        Assert.Throws<ArgumentException>(() => new HttpConnector(["file:///etc/passwd"]));
        Assert.Throws<ArgumentException>(() => new HttpConnector(sitemap: "http://127.0.0.1/sitemap.xml"));
        Assert.Throws<ArgumentException>(() => new GitLabConnector(project: "p", apiBase: "http://localhost/api/v4"));
        Assert.Throws<ArgumentException>(() => new ConfluenceConnector("http://169.254.169.254", spaces: ["ENG"]));
        Assert.Throws<ArgumentException>(() => new QdrantIndex("http://127.0.0.1:6333", "kb"));
        using var localChroma = new ChromaIndex();
        Assert.Throws<ArgumentException>(() =>
            new ChromaIndex("http://127.0.0.1:8000", "kb", httpPolicy: OutboundHttpPolicy.Default));
    }

    [Fact]
    public async Task SqliteTraceStore_Evicts_Oldest_Traces_When_MaxTraces_Is_Set()
    {
        var directory = Path.Combine(Path.GetTempPath(), "reactifact-trace-retain-" + Guid.NewGuid().ToString("N"));
        var database = Path.Combine(directory, "traces.db");
        try
        {
            var store = new SqliteTraceStore(database, maxTraces: 2);
            var app = BuildFlow().BuildApplication(new RunConfig { Traces = true, TraceStore = store });
            var first = await app.RunAsync(new Seed("one"));
            var second = await app.RunAsync(new Seed("two"));
            var third = await app.RunAsync(new Seed("three"));

            var traces = store.List();
            Assert.Equal(2, traces.Count);
            Assert.Equal([second.Trace!.Id, third.Trace!.Id], traces.Select(trace => trace.Id).ToArray());
            Assert.Null(store.Get(first.Trace!.Id));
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
    public async Task File_Session_Lock_Serializes_Two_Chat_Instances_On_Same_Session()
    {
        var directory = Path.Combine(Path.GetTempPath(), "reactifact-chat-lock-" + Guid.NewGuid().ToString("N"));
        try
        {
            var chatA = new Chat(BuildFlow().BuildApplication(), new ChatConfig
            {
                Store = new FileSessionStore(directory),
                SeedFactory = (message, _) => new Seed(message),
                ReplyFactory = result => result.Require<Answer>().Data.Text,
            });
            var chatB = new Chat(BuildFlow().BuildApplication(), new ChatConfig
            {
                Store = new FileSessionStore(directory),
                SeedFactory = (message, _) => new Seed(message),
                ReplyFactory = result => result.Require<Answer>().Data.Text,
            });

            var first = chatA.InvokeAsync("one", "shared");
            var second = chatB.InvokeAsync("two", "shared");
            var results = await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(30));

            Assert.Equal(["one", "two"], results.Select(result => result.Reply).Order(StringComparer.Ordinal).ToArray());
            var persisted = new FileSessionStore(directory).Load("shared");
            Assert.NotNull(persisted);
            Assert.Equal(2, persisted!.List<Seed>().Count);
            Assert.Equal(2, persisted.List<Answer>().Count);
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
    public async Task Http_Chat_Returns_409_On_Session_Concurrency_Conflict()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var web = builder.Build();
        web.MapReactifactChat(BuildFlow().BuildApplication(), new ReactifactChatOptions
        {
            Store = new AlwaysConflictStore(),
            SeedFactory = message => new Seed(message),
            ReplyFactory = result => result.Require<Answer>().Data.Text,
        });
        await web.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(web.Urls.First()) };
        using var request = new HttpRequestMessage(HttpMethod.Post, "/chat")
        {
            Content = new StringContent("{\"sessionId\":\"s\",\"message\":\"hi\"}",
                Encoding.UTF8, new MediaTypeHeaderValue("application/json")),
        };

        var response = await client.SendAsync(request);

        Assert.Equal(System.Net.HttpStatusCode.Conflict, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("session_conflict", document.RootElement.GetProperty("error").GetString());
    }

    private sealed class AlwaysConflictStore : IConcurrentSessionStore
    {
        private readonly InMemorySessionStore _inner = new();
        public Context? LoadVersioned(string sessionId, out long revision)
        {
            revision = 0;
            return _inner.LoadVersioned(sessionId, out revision);
        }
        public bool TrySave(string sessionId, Context context, long? expectedRevision, out long revision)
        {
            revision = 0;
            return false;
        }
        public void Save(string sessionId, Context context) => _inner.Save(sessionId, context);
        public Context? Load(string sessionId) => _inner.Load(sessionId);
        public bool Delete(string sessionId) => _inner.Delete(sessionId);
        public IReadOnlyList<string> List() => _inner.List();
    }
}
