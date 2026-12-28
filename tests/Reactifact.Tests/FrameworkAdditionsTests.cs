using System.Net;
using System.Text;
using System.Text.Json;
using Reactifact;
using Reactifact.AI;
using Reactifact.Mcp;
using Reactifact.Sqlite;

namespace Reactifact.Tests;

public class FrameworkAdditionsTests
{
    [Fact]
    public async Task McpRequestContextIsBoundDuringToolCall()
    {
        var tool = new LLMTool
        {
            Name = "whoami",
            Handler = (_, _, _) => ValueTask.FromResult<object?>(
                $"{McpRequestContext.UserId}|{McpRequestContext.Token}|{McpRequestContext.Claims.GetValueOrDefault("uid")}"),
        };
        var server = new McpServer([tool]);
        var result = await server.HandleJsonAsync(
            """{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"whoami","arguments":{}}}""",
            new McpRequestInfo
            {
                UserId = "u-1",
                Token = "caller-token",
                Claims = new Dictionary<string, object?> { ["uid"] = "u-1" },
            });
        using var document = JsonDocument.Parse(result!);
        var text = document.RootElement.GetProperty("result").GetProperty("content")[0]
            .GetProperty("text").GetString();
        Assert.Equal("u-1|caller-token|u-1", text);
        Assert.Equal("", McpRequestContext.Token);
    }

    [Fact]
    public async Task ScopedTraceStoreFiltersReadsButSavesToSharedStore()
    {
        var shared = new InMemoryTraceStore();
        var chat = new ScopedTraceStore(shared, "chat");
        var mcp = new ScopedTraceStore(shared, "mcp");
        var chatTrace = new RunTrace { Id = "run:chat", Scope = "chat" };
        var mcpTrace = new RunTrace { Id = "run:mcp", Scope = "mcp" };
        await chat.SaveAsync(chatTrace);
        await mcp.SaveAsync(mcpTrace);
        Assert.Equal(["run:chat"], chat.List().Select(trace => trace.Id).ToArray());
        Assert.Equal(["run:mcp"], mcp.List().Select(trace => trace.Id).ToArray());
        Assert.Equal(2, shared.List().Count);
        Assert.Null(chat.Get("run:mcp"));
        Assert.NotNull(mcp.Get("run:mcp"));
    }

    [Fact]
    public async Task BackgroundTraceStorePersistsQueuedTracesAndFlushes()
    {
        var inner = new InMemoryTraceStore();
        await using var writer = new BackgroundTraceStore(inner, queueCapacity: 8, background: true);
        var trace = new RunTrace { Id = "run:bg", Scope = "chat" };
        await writer.SaveAsync(trace);
        await writer.FlushAsync();
        Assert.NotNull(inner.Get("run:bg"));

        var direct = new InMemoryTraceStore();
        await using var sync = new BackgroundTraceStore(direct, background: false);
        await sync.SaveAsync(new RunTrace { Id = "run:sync", Scope = "chat" });
        Assert.NotNull(direct.Get("run:sync"));
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];
        public string? Body { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Requests.Add(request);
            Body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            return responder(request);
        }
    }

    [Fact]
    public async Task LangfuseExporterBuildsOtlpPayloadWithChildSpansAndAuth()
    {
        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK));
        using var client = new HttpClient(handler);
        var exporter = new LangfuseTraceExporter(new LangfuseTraceOptions
        {
            Host = "http://langfuse.test/",
            PublicKey = "pk",
            SecretKey = "sk",
            TraceName = "nikard-assistant",
            HttpClient = client,
        });
        var started = DateTimeOffset.UtcNow;
        var trace = new RunTrace
        {
            Id = "run:export",
            Flow = "nikard-assistant",
            Outcome = RunOutcome.Completed,
            StartedAt = started,
            DurationMs = 25,
            SessionId = "session-1",
            OwnerId = "user-1",
            Scope = "local:inner",
            Metadata = new Dictionary<string, string> { ["client_version"] = "1.2.3" },
            Spans =
            [
                new NodeSpan
                {
                    Node = "decision",
                    Stage = "decision",
                    Generation = 1,
                    Index = 0,
                    StartedAt = started,
                    DurationMs = 20,
                    Succeeded = true,
                    Committed = true,
                    Operations =
                    [
                        new TraceOperation
                        {
                            Id = "op:1",
                            Kind = OperationKinds.Retrieval,
                            Name = "knowledge.query",
                            StartedAt = started,
                            LatencyMs = 5,
                            Ok = true,
                            Attributes = new Dictionary<string, object?> { ["hits"] = 2 },
                        },
                    ],
                },
            ],
            ToolCalls =
            [
                new ToolCallSpan
                {
                    Sequence = 1,
                    Name = "search_knowledge",
                    Node = "decision",
                    Generation = 1,
                    StartedAt = started,
                    DurationMs = 3,
                    Succeeded = true,
                    Arguments = "{\"query\":\"Excel\"}",
                    Output = "[]",
                },
            ],
            LlmCalls =
            [
                new LlmCallSpan
                {
                    Sequence = 1,
                    Node = "decision",
                    Generation = 1,
                    Model = "deepseek-flash",
                    Provider = "openai-compatible",
                    StartedAt = started,
                    DurationMs = 12,
                    Succeeded = true,
                    PromptTokens = 100,
                    CompletionTokens = 20,
                    Response = "ответ",
                },
            ],
        };

        await exporter.ExportAsync(trace);

        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("http://langfuse.test/api/public/otel/v1/traces", request.RequestUri!.ToString());
        Assert.Equal("Basic", request.Headers.Authorization!.Scheme);
        Assert.Equal(
            Convert.ToBase64String(Encoding.UTF8.GetBytes("pk:sk")),
            request.Headers.Authorization.Parameter);
        using var document = JsonDocument.Parse(handler.Body!);
        var spans = document.RootElement.GetProperty("resourceSpans")[0]
            .GetProperty("scopeSpans")[0].GetProperty("spans");
        Assert.Equal(5, spans.GetArrayLength());
        var names = spans.EnumerateArray().Select(span => span.GetProperty("name").GetString()).ToArray();
        Assert.Equal("nikard-assistant", names[0]);
        Assert.Contains("decision", names);
        Assert.Contains("knowledge.query", names);
        Assert.Contains("search_knowledge", names);
        Assert.Contains("deepseek-flash", names);
        Assert.Equal("local:inner", spans[0].GetProperty("attributes").EnumerateArray()
            .Single(a => a.GetProperty("key").GetString() == "reactifact.scope")
            .GetProperty("value").GetProperty("stringValue").GetString());
        Assert.Equal("session-1", spans[0].GetProperty("attributes").EnumerateArray()
            .Single(a => a.GetProperty("key").GetString() == "langfuse.session.id")
            .GetProperty("value").GetProperty("stringValue").GetString());
        Assert.All(spans.EnumerateArray().Skip(1), span =>
            Assert.False(string.IsNullOrEmpty(span.GetProperty("parentSpanId").GetString())));
    }

    private sealed class RecordingExporter : ITraceExporter
    {
        public List<RunTrace> Exported { get; } = [];
        public bool Fail { get; set; }

        public ValueTask ExportAsync(RunTrace trace, CancellationToken cancellationToken = default)
        {
            if (Fail)
            {
                throw new InvalidOperationException("exporter down");
            }
            Exported.Add(trace);
            return ValueTask.CompletedTask;
        }
    }

    public sealed record Echo(string Text);
    public sealed record Prompt(string Text);

    [Fact]
    public async Task RuntimeInvokesTraceExportersBestEffort()
    {
        var flow = new Reactifact.Flow("export-flow");
        var input = flow.Input<Prompt>("input");
        var node = flow.Node<Echo>(
            "echo",
            ctx => new Echo(ctx.Value<Prompt>(input).Text + "!"),
            Inputs.Of(("input", input)));
        flow.Output(node);
        var failing = new RecordingExporter { Fail = true };
        var recording = new RecordingExporter();
        var app = flow.BuildApplication(new RunConfig
        {
            Traces = true,
            TraceExporters = [failing, recording],
        });
        var result = await app.RunAsync(new Prompt("hi"));
        Assert.Equal(RunOutcome.Completed, result.Outcome);
        var trace = Assert.Single(recording.Exported);
        Assert.Equal("export-flow", trace.Flow);
    }

    [Fact]
    public async Task LlmCachePersistsInSqliteAndWrapsProvider()
    {
        var path = Path.Combine(Path.GetTempPath(), "reactifact-llm-cache-tests", Guid.NewGuid().ToString("N"), "cache.db");
        try
        {
            var cache = new SqliteLLMResponseCache(path);
            cache.Set("k", "v");
            Assert.True(new SqliteLLMResponseCache(path).TryGet("k", out var value));
            Assert.Equal("v", value);

            var inner = new CountingProvider();
            var cached = new CachingLLMProvider(inner, new InMemoryLLMResponseCache());
            var wrapped = cached.WithCaching(new InMemoryLLMResponseCache());
            Assert.Same(cached, wrapped);
            var request = new LLMRequest { Messages = [LLMMessage.User("hi")] };
            await cached.CompleteAsync(request);
            await cached.CompleteAsync(request);
            Assert.Equal(1, inner.Calls);
            Assert.Equal(1, cached.CacheHits);
            Assert.Equal(1, cached.CacheMisses);
        }
        finally
        {
            var dir = Path.GetDirectoryName(path)!;
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
    }

    private sealed class CountingProvider : ILLMProvider
    {
        public int Calls { get; private set; }

        public ValueTask<LLMResponse> CompleteAsync(LLMRequest request, CancellationToken cancellationToken = default)
        {
            Calls++;
            return ValueTask.FromResult(LLMResponse.Text("ok"));
        }

        public async IAsyncEnumerable<LLMStreamEvent> StreamAsync(
            LLMRequest request,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.CompletedTask;
            yield break;
        }
    }

    [Fact]
    public void TraceMermaidMatchesPythonProvenanceAndSequenceShapes()
    {
        var started = DateTimeOffset.UtcNow;
        var trace = new RunTrace
        {
            Id = "run:mermaid",
            Flow = "demo",
            Outcome = RunOutcome.Completed,
            StartedAt = started,
            DurationMs = 12,
            Spans =
            [
                new NodeSpan
                {
                    Generation = 1,
                    Index = 0,
                    Node = "decision",
                    Trigger = new TraceEvent(EventType.ArtifactCreated, "Demo.Input", "input:1"),
                    EventArtifactType = "Demo.Input",
                    EventArtifactId = "input:1",
                    StartedAt = started,
                    DurationMs = 10,
                    Succeeded = true,
                    Committed = true,
                    Reads = [new ArtifactRef("input:1", "Demo.Input")],
                    WriteRefs =
                    [
                        new ArtifactRef("decision:abcdef1234567890", "Demo.DecisionReply") { OpType = "create" },
                        new ArtifactRef("deleted:xyz", "Reactifact.Deletion") { OpType = "delete" },
                    ],
                    Relations =
                    [
                        new TraceRelation(
                            "decision:abcdef1234567890",
                            "Demo.DecisionReply",
                            "derived_from",
                            "input:1",
                            "Demo.Input"),
                    ],
                },
            ],
            LlmCalls =
            [
                new LlmCallSpan
                {
                    Sequence = 1,
                    Node = "decision",
                    Generation = 1,
                    Model = "test-model",
                    StartedAt = started,
                    DurationMs = 4,
                    Succeeded = true,
                    PromptTokens = 10,
                    CompletionTokens = 2,
                },
            ],
        };

        var provenance = TraceMermaid.TraceProvenanceToMermaid(trace);
        Assert.StartsWith("flowchart TD", provenance);
        Assert.Contains("N0[\"DecisionReply:decision:34567890\"]", provenance);
        Assert.Contains("N1[\"Input:input:1\"]", provenance);
        Assert.Contains("N0 -->|\"derived_from\"| N1", provenance);
        Assert.DoesNotContain("Deletion", provenance);
        Assert.DoesNotContain("N2", provenance);
        var clickable = TraceMermaid.TraceProvenanceGraph(trace, clickable: true);
        Assert.Contains("click N0 href \"#artifact-decision%3Aabcdef1234567890\"", clickable.Source);
        Assert.False(clickable.Truncated);

        var sequence = TraceMermaid.TraceToMermaid(trace);
        Assert.StartsWith("sequenceDiagram", sequence);
        Assert.Contains("participant RT as Runtime", sequence);
        Assert.Contains("participant A1 as \"decision\"", sequence);
        Assert.Contains("participant LL as \"LLM (recording)\"", sequence);
        Assert.Contains("RT->>A1: artifact_created · Input", sequence);
        Assert.Contains("A1->>LL: test-model · 10 in → 2 out · 4 ms", sequence);
        Assert.Contains("A1-->>RT: 2 writes · 1 read · 10 ms", sequence);
        Assert.Contains("Note over RT: outcome=completed · duration=12 ms", sequence);
    }
}

