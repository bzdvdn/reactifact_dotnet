using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Reactifact;
using Reactifact.AspNetCore;

namespace Reactifact.Tests;

public class AspNetCoreAdapterTests
{
    private sealed record HttpPrompt(string Text);
    private sealed record HttpAnswer(string Text);
    private sealed record OtherInput(string Text);
    private sealed record ChatQuestion(string Text);
    private sealed record ChatAnswer(string Text);
    private sealed record ChatDelivery(string Text);

    private static Flow BuildEchoFlow()
    {
        var flow = new Flow("http-echo");
        var prompt = flow.Input<HttpPrompt>();
        var answer = flow.Node<HttpAnswer>(
            "answer",
            ctx => new HttpAnswer(ctx.Value<HttpPrompt>(prompt).Text.ToUpperInvariant()),
            Inputs.Of(("prompt", prompt)));
        flow.Output(answer);
        return flow;
    }

    private sealed class TestServer : IAsyncDisposable
    {
        public required WebApplication App { get; init; }
        public required HttpClient Client { get; init; }
        public required InMemoryTraceStore Store { get; init; }
        public required Application Application { get; init; }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await App.StopAsync();
            await App.DisposeAsync();
        }
    }

    private static async Task<TestServer> StartServerAsync(Action<ReactifactApiOptions>? configure = null)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        var web = builder.Build();
        var application = BuildEchoFlow().BuildApplication(new RunConfig { Budget = new Budget { MaxRuns = 10 } });
        var store = new InMemoryTraceStore();
        web.MapReactifact(application, options =>
        {
            options.TraceStore = store;
            configure?.Invoke(options);
        });
        await web.StartAsync();
        var client = new HttpClient { BaseAddress = new Uri(web.Urls.First()) };
        return new TestServer { App = web, Client = client, Store = store, Application = application };
    }

    private static StringContent Json(string body) =>
        new(body, Encoding.UTF8, new MediaTypeHeaderValue("application/json"));

    [Fact]
    public async Task Run_Endpoint_Returns_State_Hash_Artifacts_Relations_And_Trace()
    {
        await using var server = await StartServerAsync();

        var response = await server.Client.PostAsync("/run", Json("{\"text\":\"hi\"}"));

        Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = document.RootElement;
        Assert.Equal("http-echo", root.GetProperty("flow").GetString());
        Assert.Equal("completed", root.GetProperty("outcome").GetString());
        Assert.Equal(64, root.GetProperty("hash").GetString()!.Length);
        Assert.Equal(1, root.GetProperty("runs").GetInt32());
        Assert.Equal(0, root.GetProperty("errors").GetInt32());
        var artifacts = root.GetProperty("artifacts");
        Assert.Equal(2, artifacts.GetArrayLength());
        var answerArtifact = artifacts.EnumerateArray()
            .Single(artifact => artifact.GetProperty("type").GetString()!.EndsWith("HttpAnswer", StringComparison.Ordinal));
        Assert.Equal("HI", answerArtifact.GetProperty("data").GetProperty("text").GetString());
        Assert.Equal(1, answerArtifact.GetProperty("version").GetInt32());
        Assert.Equal(1, root.GetProperty("relations").GetArrayLength());
        var trace = root.GetProperty("trace");
        Assert.Equal(1, trace.GetProperty("spans").GetArrayLength());
        Assert.Equal("answer", trace.GetProperty("spans")[0].GetProperty("node").GetString());
        Assert.Equal(server.Store.Latest()!.Id, trace.GetProperty("id").GetString());

        var invalid = await server.Client.PostAsync("/run", Json("{oops"));
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, invalid.StatusCode);
        using var invalidDocument = JsonDocument.Parse(await invalid.Content.ReadAsStringAsync());
        Assert.Contains("invalid JSON", invalidDocument.RootElement.GetProperty("error").GetString());

        var empty = await server.Client.PostAsync("/run", new StringContent(""));
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, empty.StatusCode);
    }

    [Fact]
    public async Task Contracts_Endpoints_Expose_Wiring_Describe_And_Mermaid()
    {
        await using var server = await StartServerAsync();

        var contracts = await server.Client.GetAsync("/contracts");
        Assert.Equal(System.Net.HttpStatusCode.OK, contracts.StatusCode);
        using var document = JsonDocument.Parse(await contracts.Content.ReadAsStringAsync());
        Assert.Equal("http-echo", document.RootElement.GetProperty("flow").GetString());
        Assert.Equal(1, document.RootElement.GetProperty("nodes").GetArrayLength());
        Assert.Equal(1, document.RootElement.GetProperty("edges").GetArrayLength());

        var describe = await server.Client.GetStringAsync("/contracts/describe");
        Assert.Contains("Flow 'http-echo'", describe);
        var mermaid = await server.Client.GetStringAsync("/contracts/mermaid");
        Assert.Contains("flowchart LR", mermaid);
        Assert.Contains("node_answer", mermaid);
        var ui = await server.Client.GetAsync("/ui");
        Assert.Equal(System.Net.HttpStatusCode.OK, ui.StatusCode);
        Assert.StartsWith("text/html", ui.Content.Headers.ContentType!.ToString());
        Assert.Contains("Reactifact dashboard", await ui.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Traces_Endpoints_Serve_Recorded_Traces()
    {
        await using var server = await StartServerAsync();
        Assert.Equal("[]", await server.Client.GetStringAsync("/traces"));
        Assert.Equal(System.Net.HttpStatusCode.NotFound, (await server.Client.GetAsync("/traces/latest")).StatusCode);

        var runResponse = await server.Client.PostAsync("/run", Json("{\"text\":\"hi\"}"));
        using var runDocument = JsonDocument.Parse(await runResponse.Content.ReadAsStringAsync());
        var traceId = runDocument.RootElement.GetProperty("trace").GetProperty("id").GetString()!;

        using (var traces = JsonDocument.Parse(await server.Client.GetStringAsync("/traces")))
        {
            Assert.Equal(1, traces.RootElement.GetArrayLength());
            Assert.Equal(traceId, traces.RootElement[0].GetProperty("id").GetString());
        }
        using (var latest = JsonDocument.Parse(await server.Client.GetStringAsync("/traces/latest")))
        {
            Assert.Equal(traceId, latest.RootElement.GetProperty("id").GetString());
        }
        using (var byId = JsonDocument.Parse(await server.Client.GetStringAsync("/traces/" + traceId)))
        {
            Assert.Equal("http-echo", byId.RootElement.GetProperty("flow").GetString());
        }
        Assert.Equal(System.Net.HttpStatusCode.NotFound, (await server.Client.GetAsync("/traces/missing")).StatusCode);
    }

    [Fact]
    public async Task Stream_Endpoint_Sends_Progress_And_Result_As_Server_Sent_Events()
    {
        await using var server = await StartServerAsync();

        var response = await server.Client.PostAsync("/stream", Json("{\"text\":\"hi\"}"));

        Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);
        Assert.StartsWith("text/event-stream", response.Content.Headers.ContentType!.ToString());
        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("event: progress", body);
        Assert.Contains("\"kind\":\"runStarted\"", body);
        Assert.Contains("\"kind\":\"nodeStarted\"", body);
        Assert.Contains("\"kind\":\"runCompleted\"", body);
        Assert.Contains("event: result", body);

        var resultLine = body.Split("\n\n", StringSplitOptions.RemoveEmptyEntries)
            .Single(block => block.StartsWith("event: result", StringComparison.Ordinal))
            .Split('\n')
            .Single(line => line.StartsWith("data: ", StringComparison.Ordinal))["data: ".Length..];
        using var result = JsonDocument.Parse(resultLine);
        Assert.Equal("completed", result.RootElement.GetProperty("outcome").GetString());
        Assert.Equal(64, result.RootElement.GetProperty("hash").GetString()!.Length);
        Assert.Equal(2, result.RootElement.GetProperty("artifacts").GetArrayLength());
        Assert.Equal(1, result.RootElement.GetProperty("trace").GetProperty("spans").GetArrayLength());
    }

    [Fact]
    public async Task PathPrefix_And_IncludeTrace_Options_Are_Applied()
    {
        await using var server = await StartServerAsync(options =>
        {
            options.PathPrefix = "/api/reactifact/";
            options.IncludeTrace = false;
        });

        Assert.Equal(System.Net.HttpStatusCode.NotFound, (await server.Client.GetAsync("/run")).StatusCode);
        var response = await server.Client.PostAsync("/api/reactifact/run", Json("{\"text\":\"hi\"}"));
        Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.False(document.RootElement.TryGetProperty("trace", out _));
        Assert.Equal(System.Net.HttpStatusCode.OK, (await server.Client.GetAsync("/api/reactifact/contracts")).StatusCode);
    }

    [Fact]
    public async Task Chat_Endpoint_Persists_Session_And_History()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var web = builder.Build();
        var application = BuildEchoFlow().BuildApplication();
        var store = new InMemorySessionStore();
        web.MapReactifactChat(application, new ReactifactChatOptions
        {
            Store = store,
            SeedFactory = message => new HttpPrompt(message),
            ReplyFactory = result => result.Context.Latest<HttpAnswer>()?.Data.Text ?? "",
        });
        await web.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(web.Urls.First()) };

        var first = await client.PostAsync("/chat", Json("{\"sessionId\":\"s1\",\"message\":\"hi\"}"));
        Assert.Equal(System.Net.HttpStatusCode.OK, first.StatusCode);
        using (var firstJson = JsonDocument.Parse(await first.Content.ReadAsStringAsync()))
        {
            Assert.Equal("HI", firstJson.RootElement.GetProperty("reply").GetString());
            Assert.False(firstJson.RootElement.GetProperty("waiting").GetBoolean());
            Assert.Equal("s1", firstJson.RootElement.GetProperty("sessionId").GetString());
        }
        var second = await client.PostAsync("/chat", Json("{\"sessionId\":\"s1\",\"message\":\"bye\"}"));
        using (var secondJson = JsonDocument.Parse(await second.Content.ReadAsStringAsync()))
        {
            Assert.Equal("BYE", secondJson.RootElement.GetProperty("reply").GetString());
        }
        using (var history = JsonDocument.Parse(await client.GetStringAsync("/chat/history/s1")))
        {
            Assert.Equal("s1", history.RootElement.GetProperty("sessionId").GetString());
            Assert.Equal(4, history.RootElement.GetProperty("artifacts").GetArrayLength());
        }
        Assert.Equal(System.Net.HttpStatusCode.NotFound, (await client.GetAsync("/chat/history/missing")).StatusCode);
        Assert.NotNull(store.Load("s1"));
    }

    [Fact]
    public async Task Chat_Endpoint_Resumes_Pending_Question_Through_Answer_Factory()
    {
        var flow = new Flow("chat-hitl");
        var question = flow.Input<ChatQuestion>();
        var approve = flow.Node<ChatAnswer>(
            "approve",
            ctx => NodeOutput.Human<ChatAnswer>("Approve?", QuestionKind.Approval),
            Inputs.Of(("question", question)));
        var deliver = flow.Node<ChatDelivery>(
            "deliver",
            ctx => new ChatDelivery(ctx.Value<ChatAnswer>("answer").Text),
            Inputs.Of(("answer", approve)));
        flow.Output(deliver);
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var web = builder.Build();
        web.MapReactifactChat(flow.BuildApplication(), new ReactifactChatOptions
        {
            Store = new InMemorySessionStore(),
            SeedFactory = message => new ChatQuestion(message),
            ReplyFactory = result => result.Context.Latest<ChatDelivery>()?.Data.Text ?? "",
            PendingAnswerFactory = (message, typeId) =>
                typeId == ArtifactTypes.IdOf(typeof(ChatAnswer)) ? new ChatAnswer(message) : null,
        });
        await web.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(web.Urls.First()) };

        var first = await client.PostAsync("/chat", Json("{\"sessionId\":\"s1\",\"message\":\"ship?\"}"));
        using (var firstJson = JsonDocument.Parse(await first.Content.ReadAsStringAsync()))
        {
            Assert.True(firstJson.RootElement.GetProperty("waiting").GetBoolean());
            Assert.Equal("Approve?", firstJson.RootElement.GetProperty("pendingQuestion").GetString());
            Assert.Equal("", firstJson.RootElement.GetProperty("reply").GetString());
        }
        var second = await client.PostAsync("/chat", Json("{\"sessionId\":\"s1\",\"message\":\"yes\"}"));
        using (var secondJson = JsonDocument.Parse(await second.Content.ReadAsStringAsync()))
        {
            Assert.False(secondJson.RootElement.GetProperty("waiting").GetBoolean());
            Assert.Equal("yes", secondJson.RootElement.GetProperty("reply").GetString());
        }
    }

    [Fact]
    public async Task Chat_Stream_Emits_Progress_Status_And_Final_Message()
    {
        var flow = new Flow("chat-stream");
        var prompt = flow.Input<HttpPrompt>();
        var answer = flow.Node<HttpAnswer>(
            "work",
            ctx =>
            {
                ctx.Progress("Thinking about the answer…", ProgressKind.Agent,
                    new Dictionary<string, object?> { ["step"] = 1 });
                return new HttpAnswer(ctx.Value<HttpPrompt>(prompt).Text.ToUpperInvariant());
            },
            Inputs.Of(("prompt", prompt)));
        flow.Output(answer);
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var web = builder.Build();
        web.MapReactifactChat(flow.BuildApplication(), new ReactifactChatOptions
        {
            Store = new InMemorySessionStore(),
            SeedFactory = message => new HttpPrompt(message),
            ReplyFactory = result => result.Context.Latest<HttpAnswer>()?.Data.Text ?? "",
        });
        await web.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(web.Urls.First()) };

        var response = await client.PostAsync(
            "/chat/stream",
            Json("{\"sessionId\":\"stream-1\",\"message\":\"hi\"}"));

        Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);
        Assert.StartsWith("text/event-stream", response.Content.Headers.ContentType!.ToString());
        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("event: status", body);
        Assert.Contains("\"kind\":\"agent\"", body);
        Assert.Contains("Thinking about the answer…", body);
        Assert.Contains("event: message", body);
        Assert.Contains("\"reply\":\"HI\"", body);
        Assert.Contains("\"waiting\":false", body);
    }

    [Fact]
    public async Task Chat_Canonical_Api_Streams_Session_Status_Tool_Message_And_Runs_History_Delete()
    {
        var flow = new Flow("canonical-chat");
        var prompt = flow.Input<HttpPrompt>();
        var answer = flow.Node<HttpAnswer>(
            "work",
            ctx =>
            {
                ctx.Progress("Working on it…", ProgressKind.Agent);
                ctx.Progress("Running tool get_answer…", ProgressKind.Tool,
                    new Dictionary<string, object?> { ["tool"] = "get_answer" });
                return new HttpAnswer(ctx.Value<HttpPrompt>(prompt).Text.ToUpperInvariant());
            },
            Inputs.Of(("prompt", prompt)));
        flow.Output(answer);
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var web = builder.Build();
        web.MapReactifactChat(flow.BuildApplication(), new ReactifactChatOptions
        {
            Store = new InMemorySessionStore(),
            SeedFactory = message => new HttpPrompt(message),
            ReplyFactory = result => result.Context.Latest<HttpAnswer>()?.Data.Text ?? "",
        });
        await web.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(web.Urls.First()) };

        var stream = await client.PostAsync(
            "/api/chat/stream",
            Json("{\"session_id\":\"canon-1\",\"message\":\"hi\"}"));
        Assert.Equal(System.Net.HttpStatusCode.OK, stream.StatusCode);
        Assert.StartsWith("text/event-stream", stream.Content.Headers.ContentType!.ToString());
        var body = await stream.Content.ReadAsStringAsync();
        Assert.Contains("event: session", body);
        Assert.Contains("\"session_id\":\"canon-1\"", body);
        Assert.Contains("event: status", body);
        Assert.Contains("Working on it…", body);
        Assert.Contains("\"source_kind\":\"agent\"", body);
        Assert.Contains("event: tool", body);
        Assert.Contains("Running tool get_answer…", body);
        Assert.Contains("\"source_kind\":\"tool\"", body);
        Assert.Contains("event: message", body);
        Assert.Contains("\"reply\":\"HI\"", body);
        Assert.Contains("\"waiting\":false", body);

        using (var runs = JsonDocument.Parse(await client.GetStringAsync("/api/runs/canon-1")))
        {
            Assert.Equal("canon-1", runs.RootElement.GetProperty("sessionId").GetString());
            Assert.Equal(2, runs.RootElement.GetProperty("messages").GetArrayLength());
            Assert.Equal("user", runs.RootElement.GetProperty("messages")[0].GetProperty("role").GetString());
            Assert.Equal("hi", runs.RootElement.GetProperty("messages")[0].GetProperty("text").GetString());
            Assert.Equal("assistant", runs.RootElement.GetProperty("messages")[1].GetProperty("role").GetString());
            Assert.Equal("HI", runs.RootElement.GetProperty("messages")[1].GetProperty("text").GetString());
            Assert.Equal(2, runs.RootElement.GetProperty("artifacts").GetArrayLength());
            Assert.False(runs.RootElement.GetProperty("waiting").GetBoolean());
        }

        var delete = await client.DeleteAsync("/api/runs/canon-1");
        using (var deleted = JsonDocument.Parse(await delete.Content.ReadAsStringAsync()))
        {
            Assert.True(deleted.RootElement.GetProperty("ok").GetBoolean());
        }
        using (var gone = JsonDocument.Parse(await client.GetStringAsync("/api/runs/canon-1")))
        {
            Assert.Equal(0, gone.RootElement.GetProperty("messages").GetArrayLength());
            Assert.Equal(0, gone.RootElement.GetProperty("artifacts").GetArrayLength());
        }
        Assert.Equal(System.Net.HttpStatusCode.NotFound, (await client.GetAsync("/chat/history/canon-1")).StatusCode);

        var invoke = await client.PostAsync(
            "/api/chat",
            Json("{\"session_id\":\"canon-2\",\"message\":\"again\"}"));
        using (var invoked = JsonDocument.Parse(await invoke.Content.ReadAsStringAsync()))
        {
            Assert.Equal("canon-2", invoked.RootElement.GetProperty("sessionId").GetString());
            Assert.Equal("AGAIN", invoked.RootElement.GetProperty("reply").GetString());
        }
    }

    [Fact]
    public async Task Chat_Canonical_Stream_Generates_Session_And_Reports_Validation_Errors()
    {
        var flow = new Flow("canonical-new-session");
        var prompt = flow.Input<HttpPrompt>();
        var answer = flow.Node<HttpAnswer>(
            "echo",
            ctx => new HttpAnswer(ctx.Value<HttpPrompt>(prompt).Text),
            Inputs.Of(("prompt", prompt)));
        flow.Output(answer);
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var web = builder.Build();
        web.MapReactifactChat(flow.BuildApplication(), new ReactifactChatOptions
        {
            Store = new InMemorySessionStore(),
            SeedFactory = message => new HttpPrompt(message),
            ReplyFactory = result => result.Context.Latest<HttpAnswer>()?.Data.Text ?? "",
        });
        await web.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(web.Urls.First()) };

        var stream = await client.PostAsync("/api/chat/stream", Json("{\"message\":\"fresh\"}"));
        var body = await stream.Content.ReadAsStringAsync();
        Assert.Contains("event: session", body);
        Assert.Contains("\"session_id\":\"", body);
        Assert.Contains("\"reply\":\"fresh\"", body);
        var bad = await client.PostAsync("/api/chat/stream", Json("{\"session_id\":\"x\"}"));
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, bad.StatusCode);
        var deleteRuns = await client.DeleteAsync("/runs/missing");
        Assert.Equal(System.Net.HttpStatusCode.OK, deleteRuns.StatusCode);
    }

    [Fact]
    public async Task MapReactifact_Requires_SeedType_When_Flow_Has_Multiple_Input_Types()
    {
        var flow = new Flow("multi");
        var first = flow.Input<HttpPrompt>();
        var second = flow.Input<OtherInput>();
        var answer = flow.Node<HttpAnswer>(
            "answer",
            ctx => new HttpAnswer(ctx.Value<HttpPrompt>(first).Text),
            Inputs.Of(("first", first), ("second", second)));
        flow.Output(answer);
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        await using var web = builder.Build();

        var exception = Assert.Throws<InvalidOperationException>(() =>
            web.MapReactifact(flow.BuildApplication()));

        Assert.Contains("SeedType", exception.Message);
    }
}
