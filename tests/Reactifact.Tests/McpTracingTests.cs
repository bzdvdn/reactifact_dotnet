using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Logging;
using Reactifact;
using Reactifact.AI;
using Reactifact.AspNetCore;
using Reactifact.Mcp;

namespace Reactifact.Tests;

public class McpTracingTests
{
    private sealed class RecordingTraceStore : IAsyncTraceStore
    {
        public List<RunTrace> Traces { get; } = [];

        public void Save(RunTrace trace) => Traces.Add(trace);

        public ValueTask SaveAsync(RunTrace trace, CancellationToken cancellationToken = default)
        {
            Traces.Add(trace);
            return ValueTask.CompletedTask;
        }

        public RunTrace? Latest() => Traces.LastOrDefault();
        public RunTrace? Get(string id) => Traces.LastOrDefault(trace => trace.Id == id);
        public IReadOnlyList<RunTrace> List() => Traces.ToArray();
        public void Clear() => Traces.Clear();

        public ValueTask<RunTrace?> LatestAsync(CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(Latest());
        public ValueTask<RunTrace?> GetAsync(string id, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(Get(id));
        public ValueTask<IReadOnlyList<RunTrace>> ListAsync(CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(List());
        public ValueTask ClearAsync(CancellationToken cancellationToken = default)
        {
            Clear();
            return ValueTask.CompletedTask;
        }
    }

    private sealed class FailingTraceStore : IAsyncTraceStore
    {
        public void Save(RunTrace trace) => throw new InvalidOperationException("store down");

        public ValueTask SaveAsync(RunTrace trace, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("store down");

        public RunTrace? Latest() => null;
        public RunTrace? Get(string id) => null;
        public IReadOnlyList<RunTrace> List() => [];
        public void Clear() { }

        public ValueTask<RunTrace?> LatestAsync(CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<RunTrace?>(null);
        public ValueTask<RunTrace?> GetAsync(string id, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<RunTrace?>(null);
        public ValueTask<IReadOnlyList<RunTrace>> ListAsync(CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<IReadOnlyList<RunTrace>>([]);
        public ValueTask ClearAsync(CancellationToken cancellationToken = default) =>
            ValueTask.CompletedTask;
    }

    private static LLMTool EchoTool() => new()
    {
        Name = "echo",
        Description = "Echo payload.",
        Handler = (argumentsJson, _, _) =>
        {
            using var document = JsonDocument.Parse(argumentsJson);
            return ValueTask.FromResult<object?>(
                "echo:" + document.RootElement.GetProperty("text").GetString());
        },
    };

    private static LLMTool FailingTool() => new()
    {
        Name = "fail",
        Handler = (_, _, _) => throw new InvalidOperationException("boom"),
    };

    private static async Task<JsonElement> SendAsync(
        McpServer server,
        string name,
        string arguments = "{}",
        McpRequestInfo? requestInfo = null)
    {
        var request = $"{{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/call\",\"params\":{{\"name\":\"{name}\",\"arguments\":{arguments}}}}}";
        var response = await server.HandleJsonAsync(request, requestInfo);
        Assert.NotNull(response);
        using var document = JsonDocument.Parse(response!);
        return document.RootElement.Clone();
    }

    [Fact]
    public async Task Mcp_Server_Records_Standalone_Trace_With_Artifact_And_Metadata()
    {
        var store = new RecordingTraceStore();
        var config = new McpTraceConfig
        {
            TraceStore = store,
            RecordArguments = true,
            ContextFactory = info => new McpTraceContext
            {
                Scope = "mcp:test:app",
                SessionId = "mcp:session-1",
                Metadata = new Dictionary<string, string> { ["app_type"] = "demo" },
            },
        };
        var server = new McpServer([EchoTool()], tracing: config);
        var info = new McpRequestInfo
        {
            RequestId = "req-7",
            Transport = "http",
            ProtocolVersion = "2025-03-26",
            ClientName = "test-client",
            ClientVersion = "1.2.3",
            SessionId = "sess-9",
        };

        var response = await SendAsync(server, "echo",
            """{"text":"hello","api_key":"sk-secret","nested":{"password":"p","ok":1}}""", info);

        Assert.False(response.GetProperty("result").GetProperty("isError").GetBoolean());
        Assert.Equal("echo:hello",
            response.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString());
        var trace = Assert.Single(store.Traces);
        Assert.Equal("mcp", trace.Flow);
        Assert.Equal(RunOutcome.Completed, trace.Outcome);
        Assert.Equal("mcp:test:app", trace.Scope);
        Assert.Equal("mcp:session-1", trace.SessionId);
        Assert.Equal("mcp", trace.Metadata["channel"]);
        Assert.Equal("echo", trace.Metadata["mcp_tool"]);
        Assert.Equal("req-7", trace.Metadata["mcp_request_id"]);
        Assert.Equal("http", trace.Metadata["mcp_transport"]);
        Assert.Equal("2025-03-26", trace.Metadata["mcp_protocol_version"]);
        Assert.Equal("test-client", trace.Metadata["mcp_client_name"]);
        Assert.Equal("1.2.3", trace.Metadata["mcp_client_version"]);
        Assert.Equal("sess-9", trace.Metadata["mcp_session_id"]);
        Assert.Equal("demo", trace.Metadata["app_type"]);

        var span = Assert.Single(trace.Spans);
        Assert.Equal("mcp", span.Node);
        Assert.Equal("mcp", span.Stage);
        Assert.True(span.Succeeded);
        var typeId = ArtifactTypes.IdOf(typeof(McpToolCall));
        Assert.Equal(typeId, span.Trigger!.ArtifactType);
        Assert.Equal(typeId, span.EventArtifactType);
        var write = Assert.Single(span.WriteRefs);
        Assert.Equal(typeId, write.Type);
        Assert.Equal(span.EventArtifactId, write.Id);
        Assert.Equal("create", write.OpType);
        using var artifactDocument = JsonDocument.Parse(write.Data!);
        Assert.Equal("echo", artifactDocument.RootElement.GetProperty("tool").GetString());
        Assert.Equal("[redacted]",
            artifactDocument.RootElement.GetProperty("arguments").GetProperty("api_key").GetString());
        Assert.Equal("[redacted]",
            artifactDocument.RootElement.GetProperty("arguments").GetProperty("nested").GetProperty("password")
                .GetString());
        Assert.Equal("echo:hello", artifactDocument.RootElement.GetProperty("resultPreview").GetString());
        Assert.False(artifactDocument.RootElement.GetProperty("isError").GetBoolean());

        var toolCall = Assert.Single(trace.ToolCalls);
        Assert.Equal("echo", toolCall.Name);
        Assert.True(toolCall.Succeeded);
        Assert.Equal("mcp", toolCall.Node);
        Assert.Contains("api_key", toolCall.Arguments);
        Assert.Equal("echo:hello", toolCall.Output);
    }

    [Fact]
    public async Task Mcp_Server_Records_Errors_And_Classifier_Without_Changing_Response()
    {
        var store = new RecordingTraceStore();
        var server = new McpServer([FailingTool(), EchoTool()], tracing: new McpTraceConfig
        {
            TraceStore = store,
            RecordArguments = false,
            RecordOutput = true,
        });

        var failed = await SendAsync(server, "fail");
        Assert.True(failed.GetProperty("result").GetProperty("isError").GetBoolean());
        var first = Assert.Single(store.Traces);
        Assert.Equal(RunOutcome.Error, first.Outcome);
        Assert.Equal(1, first.Errors);
        Assert.False(first.Spans[0].Succeeded);
        Assert.Contains("boom", first.Spans[0].Error);
        using (var document = JsonDocument.Parse(first.Spans[0].WriteRefs[0].Data!))
        {
            Assert.True(document.RootElement.GetProperty("isError").GetBoolean());
            Assert.Empty(document.RootElement.GetProperty("arguments").EnumerateObject());
        }

        store.Clear();
        var classifiedServer = new McpServer([EchoTool()], tracing: new McpTraceConfig
        {
            TraceStore = store,
            ClassifyError = _ => "application error",
        });
        var ok = await SendAsync(classifiedServer, "echo", """{"text":"hi"}""");
        Assert.False(ok.GetProperty("result").GetProperty("isError").GetBoolean());
        var classified = Assert.Single(store.Traces);
        Assert.Equal(RunOutcome.Error, classified.Outcome);
        Assert.Equal("application error", classified.ToolCalls[0].Error);
        Assert.Equal("application error", classified.Spans[0].Error);
    }

    [Fact]
    public async Task Mcp_Server_Tracing_Redacts_Limits_And_Never_Fails_Tool()
    {
        var store = new RecordingTraceStore();
        var server = new McpServer([EchoTool()], tracing: new McpTraceConfig
        {
            TraceStore = store,
            RecordArguments = true,
            RecordOutput = false,
            Redactor = new RegexRedactor(),
            MaxDataChars = 400,
        });
        var response = await SendAsync(server, "echo",
            """{"text":"secret a@b.com","token":"abc"}""");

        Assert.False(response.GetProperty("result").GetProperty("isError").GetBoolean());
        var trace = Assert.Single(store.Traces);
        using var document = JsonDocument.Parse(trace.Spans[0].WriteRefs[0].Data!);
        Assert.Equal("", document.RootElement.GetProperty("resultPreview").GetString());
        Assert.DoesNotContain("a@b.com", trace.Spans[0].WriteRefs[0].Data, StringComparison.Ordinal);
        Assert.Equal("[redacted]",
            document.RootElement.GetProperty("arguments").GetProperty("token").GetString());
        Assert.True(trace.Spans[0].WriteRefs[0].Data!.Length <= 400);

        var failing = new McpServer([EchoTool()], tracing: new McpTraceConfig
        {
            TraceStore = new FailingTraceStore(),
            RecordArguments = true,
        });
        var ok = await SendAsync(failing, "echo", """{"text":"still-works"}""");
        Assert.False(ok.GetProperty("result").GetProperty("isError").GetBoolean());
        Assert.Equal("echo:still-works",
            ok.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString());
    }

    [Fact]
    public async Task Mcp_Server_Captures_Initialize_Client_Info_And_Defaults_To_Stdio()
    {
        var store = new RecordingTraceStore();
        var server = new McpServer([EchoTool()], tracing: new McpTraceConfig { TraceStore = store });
        var init = await server.HandleJsonAsync("""
            {"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-03-26","clientInfo":{"name":"cli","version":"0.9"}}}
            """);
        Assert.NotNull(init);

        using var input = new StringReader(
            "{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"tools/call\",\"params\":{\"name\":\"echo\",\"arguments\":{\"text\":\"hi\"}}}\n");
        using var output = new StringWriter();
        await server.ServeStdioAsync(input, output);

        var trace = Assert.Single(store.Traces);
        Assert.Equal("stdio", trace.Metadata["mcp_transport"]);
        Assert.Equal("cli", trace.Metadata["mcp_client_name"]);
        Assert.Equal("0.9", trace.Metadata["mcp_client_version"]);
        Assert.Equal("2025-03-26", trace.Metadata["mcp_protocol_version"]);
    }

    [Fact]
    public void McpTraceColumns_Define_Default_Column_For_Typed_Artifact()
    {
        var column = Assert.Single(McpTraceColumns.Default());
        Assert.Equal("MCP tool", column.Label);
        Assert.Equal("tool", column.Field);
        Assert.Equal("mcp", column.Agent);
        Assert.Equal(nameof(McpToolCall), column.Type);
        Assert.Equal(TraceColumnDirection.Write, column.Direction);
    }

    [Fact]
    public async Task Mcp_Trace_Feeds_Dedicated_Dashboard_Column()
    {
        var store = new InMemoryTraceStore();
        var server = new McpServer([EchoTool()], tracing: new McpTraceConfig { TraceStore = store });
        await SendAsync(server, "echo", """{"text":"dashboard"}""");

        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        var web = builder.Build();
        web.MapReactifactTracePages(store, prefix: "/mcp", traceColumns: McpTraceColumns.Default(),
            dashboardId: "mcp");
        await web.StartAsync();
        await using var host = web;
        using var http = new HttpClient { BaseAddress = new Uri(web.Urls.First()) };
        using var document = JsonDocument.Parse(await http.GetStringAsync("/mcp/api/ui/traces"));
        var item = document.RootElement.GetProperty("items")[0];
        Assert.Equal("echo", item.GetProperty("fields").GetProperty("MCP tool").GetString());
    }
}
