using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging;
using Reactifact;
using Reactifact.AI;
using Reactifact.AspNetCore;
using Reactifact.Knowledge;
using Reactifact.Logging;

namespace Reactifact.KnowledgeExample;

/// <summary>ASP.NET host for the knowledge example: chat SSE, traces, contracts and /knowledge status.</summary>
public static class KnowledgeServer
{
    /// <summary>Builds the knowledge web application.</summary>
    public static WebApplication BuildWebApplication(
        string? url = "http://127.0.0.1:5082",
        string? docs = null,
        string? dataDir = null,
        ILLMProvider? provider = null,
        bool detectEnvironment = true,
        ISessionStore? store = null,
        ITraceStore? traceStore = null)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        AddLocalAppSettings(builder);
        builder.Logging.AddReactifactLogging(builder.Configuration);
        if (url is not null)
        {
            builder.WebHost.UseUrls(url);
        }
        if (provider is null && detectEnvironment)
        {
            DotEnv.Load();
            var spec = LLMSpec.DetectEnvironment() ?? ReadLLMSpec(builder.Configuration);
            provider = spec?.Build(onError: error =>
                Console.Error.WriteLine($"LLM unavailable ({error.Reason}); using deterministic fallbacks."));
        }
        var web = builder.Build();
        var loggerFactory = web.Services.GetRequiredService<ILoggerFactory>();
        var backend = KnowledgeBackend.Build(
            docs: docs,
            dataDir: dataDir is null ? null : Path.Combine(dataDir, "knowledge"));
        backend.EnsureReadyAsync().AsTask().GetAwaiter().GetResult();
        var trace = traceStore ?? new InMemoryTraceStore();
        var sessions = store ?? (dataDir is null
            ? new InMemorySessionStore()
            : new FileSessionStore(Path.Combine(dataDir, "sessions")));
        var resources = KnowledgeResources.Build(provider, backend);
        resources.LoggerFactory = loggerFactory;
        var app = KnowledgeFlow.BuildFlow().BuildApplication(new RunConfig
        {
            Resources = resources,
            Budget = new Budget { MaxRuns = 200 },
            MaxConcurrency = 4,
            Traces = true,
            TraceStore = trace,
        });
        var chat = new Chat(app, new ChatConfig
        {
            Store = sessions,
            SeedFactory = (message, sessionId) => new UserQuery(message, sessionId),
            ReplyFactory = KnowledgeAssistant.TerminalReply,
            DataFactory = KnowledgeAssistant.State,
            HistoryFactory = KnowledgeAssistant.History,
            Memory = new ChatMemory
            {
                MessageTypes = [typeof(UserQuery), typeof(ChatReply), typeof(Answer)],
                Keep = 500,
            },
        });

        web.MapReactifact(app, options =>
        {
            options.TraceStore = trace;
            options.IncludeTrace = true;
            options.TraceColumns =
            [
                new TraceColumn
                {
                    Label = "Question",
                    Type = ArtifactTypes.IdOf(typeof(UserQuery)),
                    Field = "text",
                    Direction = TraceColumnDirection.Read,
                    Scope = TraceColumnScope.Session,
                },
                new TraceColumn
                {
                    Label = "Answer",
                    Type = ArtifactTypes.IdOf(typeof(Answer)),
                    Field = "text",
                    Scope = TraceColumnScope.Session,
                },
                new TraceColumn
                {
                    Label = "Sources",
                    Type = ArtifactTypes.IdOf(typeof(Answer)),
                    Field = "sources",
                    Scope = TraceColumnScope.Session,
                },
            ];
        });

        web.MapPost("/api/chat/stream", (Delegate)((HttpContext context) => HandleChatStreamAsync(context, chat)));
        web.MapPost("/api/chat", (Delegate)((HttpContext context) => HandleChatAsync(context, chat)));
        web.MapRouteGet("/api/runs/{sessionId}", (string sessionId, HttpContext context) =>
            HandleHistoryAsync(sessionId, context, chat));
        web.MapRouteDelete("/api/runs/{sessionId}", (string sessionId, HttpContext context) =>
            HandleDeleteAsync(sessionId, context, chat));
        web.MapRouteGet("/runs/{sessionId}", (string sessionId, HttpContext context) =>
            HandleHistoryAsync(sessionId, context, chat));
        web.MapRouteDelete("/runs/{sessionId}", (string sessionId, HttpContext context) =>
            HandleDeleteAsync(sessionId, context, chat));
        foreach (var knowledgeApi in new[] { "/api/knowledge", "/knowledge/api/knowledge" })
        {
            web.MapGet($"{knowledgeApi}/status", () => HandleKnowledgeStatusAsync(backend));
            web.MapGet($"{knowledgeApi}/jobs", (Delegate)((HttpContext context) => HandleKnowledgeJobsAsync(context, backend)));
            web.MapGet($"{knowledgeApi}/jobs/{{id}}", (string id) => HandleKnowledgeJobAsync(id, backend));
            web.MapPost($"{knowledgeApi}/jobs/{{id}}/cancel", (string id) => HandleKnowledgeJobCancelAsync(id, backend));
        }
        web.MapGet("/knowledge", () => KnowledgePage("knowledge.html"));
        web.MapGet("/knowledge/{**rest}", () => KnowledgePage("knowledge.html"));
        web.MapGet("/", () => Results.Content(ReadWebAsset("index.html"), "text/html; charset=utf-8"));
        web.MapGet("/health", () => Results.Json(new Dictionary<string, object?> { ["ok"] = true }));
        web.MapGet("/api/health", () => Results.Json(new Dictionary<string, object?> { ["ok"] = true }));

        var webRoot = Path.Combine(AppContext.BaseDirectory, "knowledge-web");
        if (Directory.Exists(webRoot))
        {
            var files = new PhysicalFileProvider(webRoot);
            web.UseStaticFiles(new StaticFileOptions { FileProvider = files });
        }
        return web;
    }

    private static async Task<IResult> HandleChatStreamAsync(HttpContext context, Chat chat)
    {
        var (request, error) = await ReadChatRequestAsync(context).ConfigureAwait(false);
        if (request is null || error is not null)
        {
            return Results.Json(new Dictionary<string, object?> { ["error"] = error ?? "invalid request" },
                JsonDefaults.Options, statusCode: StatusCodes.Status400BadRequest);
        }
        var sid = request.Value.SessionId ?? Guid.NewGuid().ToString("N");
        context.Response.StatusCode = StatusCodes.Status200OK;
        context.Response.ContentType = "text/event-stream; charset=utf-8";
        context.Response.Headers.CacheControl = "no-cache";
        context.Response.Headers["X-Accel-Buffering"] = "no";
        await context.Response.StartAsync(context.RequestAborted).ConfigureAwait(false);
        try
        {
            await foreach (var item in chat.StreamAsync(request.Value.Message, sid, context.RequestAborted)
                               .ConfigureAwait(false))
            {
                switch (item.Kind)
                {
                    case ChatEventKind.Session:
                        await WriteSseAsync(context.Response, "session",
                            new Dictionary<string, object?> { ["session_id"] = item.SessionId },
                            context.RequestAborted).ConfigureAwait(false);
                        break;
                    case ChatEventKind.Status:
                    case ChatEventKind.Tool:
                        await WriteSseAsync(context.Response,
                            item.Kind == ChatEventKind.Tool ? "tool" : "status",
                            new Dictionary<string, object?>
                            {
                                ["message"] = item.Message,
                                ["data"] = item.Data.Count == 0 ? null : item.Data,
                            }, context.RequestAborted).ConfigureAwait(false);
                        break;
                    case ChatEventKind.Message:
                        if (item.Result is { } result)
                        {
                            await WriteSseAsync(context.Response, "message", MessagePayload(result),
                                context.RequestAborted).ConfigureAwait(false);
                        }
                        break;
                }
            }
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            await WriteSseAsync(context.Response, "error",
                new Dictionary<string, object?> { ["error"] = ex.Message }, context.RequestAborted)
                .ConfigureAwait(false);
        }
        return Results.Empty;
    }

    private static async Task<IResult> HandleChatAsync(HttpContext context, Chat chat)
    {
        var (request, error) = await ReadChatRequestAsync(context).ConfigureAwait(false);
        if (request is null || error is not null)
        {
            return Results.Json(new Dictionary<string, object?> { ["error"] = error ?? "invalid request" },
                JsonDefaults.Options, statusCode: StatusCodes.Status400BadRequest);
        }
        var sid = request.Value.SessionId ?? Guid.NewGuid().ToString("N");
        var turn = await chat.InvokeAsync(request.Value.Message, sid, context.RequestAborted).ConfigureAwait(false);
        return Results.Json(MessagePayload(turn), JsonDefaults.Options);
    }

    private static Dictionary<string, object?> MessagePayload(ChatTurnResult result)
    {
        var payload = new Dictionary<string, object?>
        {
            ["session_id"] = result.SessionId,
            ["reply"] = result.Reply,
            ["waiting"] = result.Waiting,
            ["sources"] = Array.Empty<string>(),
            ["claims"] = Array.Empty<object>(),
            ["calculations"] = Array.Empty<object>(),
        };
        if (result.Data is IDictionary<string, object?> state)
        {
            foreach (var key in new[] { "sources", "claims", "calculations", "insufficient" })
            {
                if (state.TryGetValue(key, out var value))
                {
                    payload[key] = value;
                }
            }
        }
        return payload;
    }

    private static async Task<IResult> HandleHistoryAsync(string sessionId, HttpContext context, Chat chat)
    {
        var state = await chat.HistoryAsync(sessionId, context.RequestAborted).ConfigureAwait(false)
                    ?? new Dictionary<string, object?>
                    {
                        ["messages"] = Array.Empty<object>(),
                        ["waiting"] = false,
                    };
        return Results.Json(state, JsonDefaults.Options);
    }

    private static async Task<IResult> HandleDeleteAsync(string sessionId, HttpContext context, Chat chat)
    {
        await chat.DeleteSessionAsync(sessionId, context.RequestAborted).ConfigureAwait(false);
        return Results.Json(new Dictionary<string, object?> { ["ok"] = true }, JsonDefaults.Options);
    }

    private static async Task<IResult> HandleKnowledgeStatusAsync(KnowledgeBackend backend)
    {
        var sources = new List<Dictionary<string, object?>>();
        foreach (var (sourceId, documents) in backend.DocStore.Sources())
        {
            var runs = backend.DocStore.Runs(sourceId).Select(ToRunDictionary).ToArray();
            sources.Add(new Dictionary<string, object?>
            {
                ["source_id"] = sourceId,
                ["documents"] = documents,
                ["runs"] = runs,
                ["last_run"] = runs.Length > 0 ? runs[0] : null,
            });
        }
        int? count = null;
        if (backend.Pipeline.Index is ICountableIndex countable)
        {
            count = await countable.CountAsync().ConfigureAwait(false);
        }
        return Results.Json(new Dictionary<string, object?>
        {
            ["generated_at"] = DateTimeOffset.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ"),
            ["index"] = new Dictionary<string, object?>
            {
                ["type"] = backend.Pipeline.Index.GetType().Name,
                ["count"] = count,
            },
            ["sources"] = sources,
        }, JsonDefaults.Options);
    }

    private static async Task<IResult> HandleKnowledgeJobsAsync(HttpContext context, KnowledgeBackend backend)
    {
        var query = context.Request.Query;
        var source = query["source"].FirstOrDefault();
        var status = query["status"].FirstOrDefault();
        var limit = 20;
        if (query["limit"].FirstOrDefault() is { } rawLimit &&
            int.TryParse(rawLimit, out var parsed) && parsed > 0)
        {
            limit = parsed;
        }
        var jobs = await backend.Ledger.ListAsync(source, status, limit, context.RequestAborted).ConfigureAwait(false);
        return Results.Json(jobs.Select(job => job.ToDictionary()).ToArray(), JsonDefaults.Options);
    }

    private static async Task<IResult> HandleKnowledgeJobAsync(string id, KnowledgeBackend backend)
    {
        var job = await backend.Ledger.GetAsync(id).ConfigureAwait(false);
        if (job is null)
        {
            return Results.Json(new Dictionary<string, object?> { ["detail"] = "job not found" },
                JsonDefaults.Options, statusCode: StatusCodes.Status404NotFound);
        }
        return Results.Json(job.ToDictionary(), JsonDefaults.Options);
    }

    private static async Task<IResult> HandleKnowledgeJobCancelAsync(string id, KnowledgeBackend backend)
    {
        var job = await backend.Ledger.GetAsync(id).ConfigureAwait(false);
        if (job is null)
        {
            return Results.Json(new Dictionary<string, object?> { ["detail"] = "job not found" },
                JsonDefaults.Options, statusCode: StatusCodes.Status404NotFound);
        }
        await backend.Ledger.CancelAsync(id).ConfigureAwait(false);
        return Results.Json(new Dictionary<string, object?> { ["ok"] = true, ["id"] = id }, JsonDefaults.Options);
    }

    private static Dictionary<string, object?> ToRunDictionary(RunRecord run) => new()
    {
        ["at"] = run.At,
        ["ok"] = run.Ok,
        ["error"] = run.Error,
        ["duration_seconds"] = run.DurationSeconds,
        ["documents"] = run.Documents,
        ["chunks"] = run.Chunks,
        ["changed"] = run.Changed,
        ["skipped"] = run.Skipped,
        ["deleted"] = run.Deleted,
        ["embed_cache_hits"] = run.EmbedCacheHits,
        ["embed_cache_misses"] = run.EmbedCacheMisses,
    };

    private static async Task<((string Message, string? SessionId)? Request, string? Error)> ReadChatRequestAsync(
        HttpContext context)
    {
        try
        {
            using var document = await JsonDocument.ParseAsync(context.Request.Body,
                cancellationToken: context.RequestAborted).ConfigureAwait(false);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return (null, "message is required");
            }
            string? message = null;
            if (root.TryGetProperty("message", out var messageElement) &&
                messageElement.ValueKind == JsonValueKind.String)
            {
                message = messageElement.GetString();
            }
            if (string.IsNullOrWhiteSpace(message))
            {
                return (null, "message is required");
            }
            string? sessionId = null;
            if (root.TryGetProperty("session_id", out var snake) && snake.ValueKind == JsonValueKind.String)
            {
                sessionId = snake.GetString();
            }
            if (string.IsNullOrWhiteSpace(sessionId) &&
                root.TryGetProperty("sessionId", out var camel) && camel.ValueKind == JsonValueKind.String)
            {
                sessionId = camel.GetString();
            }
            return ((message!, string.IsNullOrWhiteSpace(sessionId) ? null : sessionId), null);
        }
        catch (JsonException ex)
        {
            return (null, "invalid JSON: " + ex.Message);
        }
    }

    private static async Task WriteSseAsync(
        HttpResponse response,
        string eventName,
        object payload,
        CancellationToken cancellationToken)
    {
        var json = JsonSerializer.Serialize(payload, JsonDefaults.Options);
        await response.WriteAsync($"event: {eventName}\ndata: {json}\n\n", cancellationToken).ConfigureAwait(false);
        await response.Body.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    private static IResult KnowledgePage(string asset)
    {
        var html = ReadWebAsset(asset).Replace("__BASE__", "/knowledge", StringComparison.Ordinal);
        return Results.Content(html, "text/html; charset=utf-8");
    }

    private static string ReadWebAsset(string name)
    {
        var local = Path.Combine(AppContext.BaseDirectory, "knowledge-web", name);
        if (File.Exists(local))
        {
            return File.ReadAllText(local);
        }
        var source = Path.Combine(Directory.GetCurrentDirectory(), "examples", "Reactifact.Knowledge", name);
        return File.Exists(source) ? File.ReadAllText(source) : $"missing asset: {name}";
    }

    private static void AddLocalAppSettings(WebApplicationBuilder builder)
    {
        foreach (var start in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
        {
            var directory = new DirectoryInfo(Path.GetFullPath(start));
            while (directory is not null)
            {
                var candidate = Path.Combine(directory.FullName, "appsettings.json");
                if (File.Exists(candidate))
                {
                    builder.Configuration.AddJsonFile(
                        new PhysicalFileProvider(directory.FullName),
                        "appsettings.json",
                        optional: true,
                        reloadOnChange: false);
                    return;
                }
                directory = directory.Parent;
            }
        }
    }

    private static LLMSpec? ReadLLMSpec(IConfiguration configuration)
    {
        var section = configuration.GetSection("Reactifact:AI");
        var values = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        foreach (var child in section.GetChildren())
        {
            if (child.Value is not null)
            {
                values[child.Key] = child.Value;
            }
        }
        return values.Count == 0 ? null : LLMSpec.FromMapping(values);
    }
}

internal static class KnowledgeServerEndpointExtensions
{
    public static IEndpointConventionBuilder MapRouteGet(
        this WebApplication app, string pattern, Delegate handler) =>
        app.MapGet(pattern, handler);

    public static IEndpointConventionBuilder MapRouteDelete(
        this WebApplication app, string pattern, Delegate handler) =>
        app.MapDelete(pattern, handler);
}
