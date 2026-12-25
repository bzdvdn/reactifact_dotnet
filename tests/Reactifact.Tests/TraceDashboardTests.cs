using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Logging;
using Reactifact;
using Reactifact.AI;
using Reactifact.AspNetCore;

namespace Reactifact.Tests;

public class TraceDashboardTests
{
    private sealed record Prompt(string Text);
    private sealed record Answer(string Text);

    private static async Task<(WebApplication Web, HttpClient Client, InMemoryTraceStore Store, Application App)>
        StartAsync(
            Application? app = null,
            InMemoryTraceStore? store = null,
            Action<ReactifactDashboardOptions>? configure = null)
    {
        var flow = new Flow("ui-flow");
        var prompt = flow.Input<Prompt>();
        var answer = flow.Node<Answer>(
            "answer",
            ctx => new Answer(ctx.Value<Prompt>(prompt).Text.ToUpperInvariant()),
            Inputs.Of(("prompt", prompt)));
        flow.Output(answer);
        var application = app ?? flow.BuildApplication();
        var traceStore = store ?? new InMemoryTraceStore();
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        var web = builder.Build();
        web.MapReactifactDashboard(application, options =>
        {
            options.TraceStore = traceStore;
            configure?.Invoke(options);
        });
        await web.StartAsync();
        var client = new HttpClient { BaseAddress = new Uri(web.Urls.First()) };
        return (web, client, traceStore, application);
    }

    private static StringContent Json(string body) =>
        new(body, Encoding.UTF8, new MediaTypeHeaderValue("application/json"));

    [Fact]
    public async Task Ui_Trace_Api_Supports_Tags_Export_Compare_History_And_Delete()
    {
        var (web, client, store, app) = await StartAsync();
        await using var host = web;
        using var http = client;
        var first = await app.WithTraceStore(store).RunAsync(new Prompt("one"));
        var second = await app.WithTraceStore(store).RunAsync(new Prompt("two"));
        var firstId = first.Trace!.Id;
        var secondId = second.Trace!.Id;

        var tagResponse = await http.PostAsync(
            "/api/ui/traces/tags",
            Json($"{{\"run_ids\":[\"{firstId}\",\"{secondId}\"],\"tag\":\"bad-prompt\",\"note\":\"fix it\"}}"));
        Assert.Equal(System.Net.HttpStatusCode.OK, tagResponse.StatusCode);
        using (var tags = JsonDocument.Parse(await http.GetStringAsync("/api/ui/tags")))
        {
            Assert.Equal("bad-prompt", tags.RootElement.GetProperty("items")[0].GetProperty("name").GetString());
            Assert.Equal(2, tags.RootElement.GetProperty("items")[0].GetProperty("count").GetInt32());
        }
        using (var list = JsonDocument.Parse(await http.GetStringAsync("/api/ui/traces?tag=bad-prompt&q=answer")))
        {
            Assert.Equal(2, list.RootElement.GetProperty("total").GetInt32());
            Assert.Equal(2, list.RootElement.GetProperty("stats").GetProperty("runs").GetInt32());
            Assert.Equal("bad-prompt", list.RootElement.GetProperty("items")[0].GetProperty("tags")[0]
                .GetProperty("tag").GetString());
        }
        var export = await http.GetStringAsync("/api/ui/traces/export?format=jsonl&limit=10");
        Assert.Contains(firstId, export);
        Assert.Contains("bad-prompt", export);
        using (var compare = JsonDocument.Parse(
                   await http.GetStringAsync($"/api/ui/traces/{firstId}/compare?with={secondId}")))
        {
            Assert.Equal(firstId, compare.RootElement.GetProperty("left").GetString());
            Assert.True(compare.RootElement.GetProperty("summary").GetProperty("spans").TryGetProperty("delta", out _));
        }
        using (var history = JsonDocument.Parse(
                   await http.GetStringAsync("/api/ui/artifacts/" + Uri.EscapeDataString(first.Trace.Spans[0].WriteRefs[0].Id) + "/runs")))
        {
            Assert.Equal(1, history.RootElement.GetProperty("total").GetInt32());
            Assert.NotEqual(JsonValueKind.Undefined,
                history.RootElement.GetProperty("items")[0].GetProperty("occurrences")[0].GetProperty("role").ValueKind);
        }
        var remove = await http.PostAsync(
            "/api/ui/traces/tags/remove",
            Json($"{{\"run_ids\":[\"{firstId}\"],\"tag\":\"bad-prompt\"}}"));
        Assert.Equal(System.Net.HttpStatusCode.OK, remove.StatusCode);
        Assert.True((await http.DeleteAsync("/api/ui/traces/" + secondId)).IsSuccessStatusCode);
        using (var list = JsonDocument.Parse(await http.GetStringAsync("/api/ui/traces")))
        {
            Assert.Equal(1, list.RootElement.GetProperty("total").GetInt32());
        }
        Assert.Equal(System.Net.HttpStatusCode.NotFound, (await http.GetAsync("/api/ui/traces/" + secondId)).StatusCode);
    }

    [Fact]
    public async Task Ui_Trace_Api_Exposes_Llm_Messages_And_Tool_Details()
    {
        var flow = new Flow("llm-tools");
        var prompt = flow.Input<Prompt>();
        var answer = flow.Node<Answer>(
            "assistant",
            async ctx =>
            {
                var provider = ctx.Resources.Require<ILLMProvider>();
                var response = await provider.CompleteAsync(new LLMRequest
                {
                    Messages = [LLMMessage.User(ctx.Value<Prompt>(prompt).Text)],
                    Model = "fake-model",
                });
                var catalog = ctx.Resources.Require<LLMToolCatalog>();
                var output = await catalog.InvokeAsync("echo_tool", "{\"value\":\"hello\"}");
                return new Answer(response.Message.Content + "|" + output);
            },
            Inputs.Of(("prompt", prompt)));
        flow.Output(answer);
        var resources = new RuntimeResources();
        resources.Register<ILLMProvider>(new FakeLLMProvider("fine").WithTracing());
        resources.Register(new LLMToolCatalog(
        [
            new LLMTool
            {
                Name = "echo_tool",
                Description = "Echo input.",
                Handler = (arguments, _, _) => ValueTask.FromResult<object?>("echo:" + arguments),
            },
        ]));
        var app = flow.BuildApplication(new RunConfig { Resources = resources, Traces = true });
        var (web, client, store, _) = await StartAsync(app);
        await using var host = web;
        using var http = client;
        _ = await app.WithTraceStore(store).RunAsync(new Prompt("hi"));
        var id = store.Latest()!.Id;

        using var document = JsonDocument.Parse(await http.GetStringAsync("/api/ui/traces/" + id));
        var span = document.RootElement.GetProperty("spans")[0];
        var llm = span.GetProperty("llm_calls")[0];
        Assert.Equal("fake-model", llm.GetProperty("model").GetString());
        Assert.Equal("hi", llm.GetProperty("messages")[0].GetProperty("content").GetString());
        Assert.Equal("fine", llm.GetProperty("response").GetString());
        var tool = span.GetProperty("tools")[0];
        Assert.Equal("echo_tool", tool.GetProperty("tool").GetString());
        Assert.Equal("hello", tool.GetProperty("args").GetProperty("value").GetString());
        Assert.Contains("echo:", tool.GetProperty("output").GetString());
        Assert.Equal(1, span.GetProperty("contract").GetProperty("produces").GetArrayLength());
        var trace = store.Latest()!;
        Assert.Equal("assistant", trace.LlmCalls[0].Node);
        Assert.Equal(1, trace.LlmCalls[0].Generation);
        Assert.NotEmpty(trace.ToolCalls[0].Arguments!);
    }

    [Fact]
    public async Task Trace_Columns_Project_Custom_And_Chat_Fields()
    {
        var columns = TraceColumns.Chat().Concat(
        [
            new TraceColumn
            {
                Label = "Answer",
                Field = "text",
                Agent = "answer",
                Direction = TraceColumnDirection.Write,
                Type = ArtifactTypes.IdOf(typeof(Answer)),
            },
        ]).ToArray();
        var (web, client, store, _) = await StartAsync(configure: options => options.TraceColumns = columns);
        await using var host = web;
        using var http = client;
        var response = await http.PostAsync("/run", Json("{\"text\":\"hello\"}"));
        Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);
        var id = store.Latest()!.Id;

        using (var columnsJson = JsonDocument.Parse(await http.GetStringAsync("/api/ui/columns")))
        {
            Assert.Equal(5, columnsJson.RootElement.GetProperty("total").GetInt32());
            Assert.Equal("Answer", columnsJson.RootElement.GetProperty("items")[4].GetProperty("label").GetString());
        }
        using (var list = JsonDocument.Parse(await http.GetStringAsync("/api/ui/traces")))
        {
            var fields = list.RootElement.GetProperty("items")[0].GetProperty("fields");
            Assert.Equal("hello", fields.GetProperty("User message").GetString());
            Assert.Equal("HELLO", fields.GetProperty("Assistant message").GetString());
            Assert.Equal("HELLO", fields.GetProperty("Answer").GetString());
        }
        using (var detail = JsonDocument.Parse(await http.GetStringAsync("/api/ui/traces/" + id)))
        {
            var fields = detail.RootElement.GetProperty("fields");
            Assert.Equal("HELLO", fields.GetProperty("Answer").GetString());
        }
    }

    [Fact]
    public async Task Chat_Traces_Carry_Session_Id()
    {
        var flow = new Flow("chat-traces");
        var prompt = flow.Input<Prompt>();
        var answer = flow.Node<Answer>(
            "answer",
            ctx => new Answer(ctx.Value<Prompt>(prompt).Text),
            Inputs.Of(("prompt", prompt)));
        flow.Output(answer);
        var store = new InMemoryTraceStore();
        var app = flow.BuildApplication(new RunConfig { TraceStore = store, Traces = true });
        var chat = new Chat(app, new ChatConfig
        {
            SeedFactory = (message, _) => new Prompt(message),
            ReplyFactory = result => result.Require<Answer>().Data.Text,
        });

        await chat.InvokeAsync("hello", "chat-session");

        Assert.Equal("chat-session", store.Latest()!.SessionId);
    }

    [Fact]
    public async Task Ui_Sessions_And_Hitl_Endpoints_Project_Session_Timeline()
    {
        var (web, client, store, _) = await StartAsync();
        await using var host = web;
        using var http = client;
        var questionType = ArtifactTypes.IdOf(typeof(PendingQuestion));
        var questionData = JsonSerializer.Serialize(new PendingQuestion
        {
            Question = "Ship it?",
            Kind = QuestionKind.Approval,
            AnswerTypeId = ArtifactTypes.IdOf(typeof(string)),
            Status = QuestionStatus.Pending,
        }, JsonDefaults.Options);
        var resolvedData = JsonSerializer.Serialize(new PendingQuestion
        {
            Question = "Ship it?",
            Kind = QuestionKind.Approval,
            AnswerTypeId = ArtifactTypes.IdOf(typeof(string)),
            Status = QuestionStatus.Answered,
            Resolution = new Dictionary<string, object?> { ["approved"] = true },
        }, JsonDefaults.Options);
        var ask = new RunTrace
        {
            Id = "run:ask",
            Flow = "ui-flow",
            SessionId = "session-1",
            Outcome = RunOutcome.Completed,
            StartedAt = DateTimeOffset.UtcNow.AddSeconds(-10),
            DurationMs = 12,
            Runs = 1,
            Iterations = 1,
            Spans =
            [
                new NodeSpan
                {
                    Generation = 1,
                    Node = "ask",
                    EventArtifactType = ArtifactTypes.IdOf(typeof(Prompt)),
                    EventArtifactId = "prompt:1",
                    Succeeded = true,
                    Committed = true,
                    StartedAt = DateTimeOffset.UtcNow.AddSeconds(-10),
                    DurationMs = 10,
                    WriteRefs =
                    [
                        new ArtifactRef("pendingquestion:q1", questionType)
                        {
                            Version = 1,
                            OpType = "create",
                            Data = questionData,
                        },
                    ],
                },
            ],
            AskedQuestionIds = ["pendingquestion:q1"],
        };
        var resume = new RunTrace
        {
            Id = "run:resume",
            Flow = "ui-flow",
            SessionId = "session-1",
            Outcome = RunOutcome.Completed,
            StartedAt = DateTimeOffset.UtcNow,
            DurationMs = 8,
            Runs = 1,
            Iterations = 1,
            Spans =
            [
                new NodeSpan
                {
                    Generation = 1,
                    Node = "human:approval",
                    EventArtifactType = questionType,
                    EventArtifactId = "pendingquestion:q1",
                    Succeeded = true,
                    Committed = true,
                    StartedAt = DateTimeOffset.UtcNow,
                    DurationMs = 5,
                    WriteRefs =
                    [
                        new ArtifactRef("pendingquestion:q1", questionType)
                        {
                            Version = 2,
                            OpType = "update",
                            Data = resolvedData,
                        },
                        new ArtifactRef("human:pendingquestion:q1", "answer")
                        {
                            Version = 1,
                            OpType = "create",
                            Data = "{\"approved\":true}",
                        },
                    ],
                },
            ],
            ResumedQuestionId = "pendingquestion:q1",
            ResumedQuestionIds = ["pendingquestion:q1"],
        };
        store.Save(ask);
        store.Save(resume);

        using (var sessions = JsonDocument.Parse(await http.GetStringAsync("/api/ui/sessions")))
        {
            Assert.Equal(1, sessions.RootElement.GetProperty("total").GetInt32());
            Assert.Equal("session-1", sessions.RootElement.GetProperty("items")[0].GetProperty("session_id").GetString());
            Assert.Equal(2, sessions.RootElement.GetProperty("items")[0].GetProperty("runs").GetInt32());
        }
        using (var timeline = JsonDocument.Parse(await http.GetStringAsync("/api/ui/sessions/session-1/timeline")))
        {
            var root = timeline.RootElement;
            Assert.Equal("session-1", root.GetProperty("session_id").GetString());
            Assert.Equal(2, root.GetProperty("total_runs").GetInt32());
            Assert.Equal("Ship it?", root.GetProperty("questions")[0].GetProperty("question").GetString());
            Assert.True(root.GetProperty("questions")[0].GetProperty("answered").GetBoolean());
            Assert.Equal(2, root.GetProperty("runs").GetArrayLength());
            Assert.Equal("asked", root.GetProperty("runs")[0].GetProperty("questions")[0].GetProperty("role").GetString());
            Assert.Equal("resumed", root.GetProperty("runs")[1].GetProperty("questions")[0].GetProperty("role").GetString());
        }
        var page = await http.GetStringAsync("/sessions/session-1");
        Assert.Contains("SESSION_ID=\"session-1\"", page);
        using (var hitl = JsonDocument.Parse(await http.GetStringAsync("/api/ui/hitl")))
        {
            Assert.Equal(1, hitl.RootElement.GetProperty("stats").GetProperty("total").GetInt32());
            Assert.Equal(1, hitl.RootElement.GetProperty("stats").GetProperty("answered").GetInt32());
            Assert.Equal("answered", hitl.RootElement.GetProperty("items")[0].GetProperty("status").GetString());
            Assert.Equal("yes", hitl.RootElement.GetProperty("items")[0].GetProperty("resolution").GetString());
        }
        Assert.Contains("HITL inbox", await http.GetStringAsync("/hitl"));
        Assert.Contains("Sessions", await http.GetStringAsync("/sessions"));
    }

    [Fact]
    public async Task Multiple_Trace_Dashboards_Namespace_Browser_Preferences()
    {
        var store = new InMemoryTraceStore();
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        var web = builder.Build();
        web.MapReactifactTracePages(store, prefix: "/chat", dashboardId: "chat");
        web.MapReactifactTracePages(store, prefix: "/mcp", dashboardId: "mcp");
        await web.StartAsync();
        await using var host = web;
        using var http = new HttpClient { BaseAddress = new Uri(web.Urls.First()) };

        var chat = await http.GetStringAsync("/chat/traces");
        Assert.Contains("const DASHBOARD_ID=\"chat\";", chat);
        Assert.Contains("reactifact-views:'+DASHBOARD_ID", chat);
        var mcp = await http.GetStringAsync("/mcp/traces");
        Assert.Contains("const DASHBOARD_ID=\"mcp\";", mcp);
        Assert.Contains("reactifact-columns:'+DASHBOARD_ID", mcp);

        var legacy = await StartAsync();
        await using var legacyHost = legacy.Web;
        using var legacyHttp = legacy.Client;
        var defaultPage = await legacyHttp.GetStringAsync("/traces");
        Assert.Contains("const DASHBOARD_ID=\"\";", defaultPage);
        Assert.Contains("reactifact-views", defaultPage);
    }
}
