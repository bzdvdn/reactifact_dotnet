using Microsoft.Extensions.DependencyInjection;
using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging;
using Reactifact;
using Reactifact.AI;
using Reactifact.AspNetCore;
using Reactifact.Logging;

namespace Reactifact.DevOps;

/// <summary>HTTP host for the DevOps assistant: per-user resources, chat SSE, traces and contracts.</summary>
public static class DevOpsServer
{
    public const string AdminUser = "admin1";

    /// <summary>Builds the DevOps web application.</summary>
    public static WebApplication BuildWebApplication(
        string? url = "http://127.0.0.1:5081",
        string? dataDir = null,
        ISessionStore? store = null,
        ITraceStore? traceStore = null,
        ILLMProvider? provider = null,
        bool detectEnvironment = true,
        GuardrailAction onViolation = GuardrailAction.Block)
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
                Console.Error.WriteLine($"LLM unavailable ({error.Reason}); using deterministic routing."));
        }
        var web = builder.Build();
        var loggerFactory = web.Services.GetRequiredService<ILoggerFactory>();
        var trace = traceStore ?? new InMemoryTraceStore();
        var sessions = store ?? (dataDir is null
            ? new InMemorySessionStore()
            : new FileSessionStore(Path.Combine(dataDir, "sessions")));
        IKeyValueStore sharedBackend = dataDir is null
            ? new InMemoryKeyValueStore()
            : new FileKeyValueStore(Path.Combine(dataDir, "memory.json"));
        var apps = new ConcurrentDictionary<string, Application>(StringComparer.Ordinal);
        var chats = new ConcurrentDictionary<string, Chat>(StringComparer.Ordinal);
        var resourcesByUser = new ConcurrentDictionary<string, RuntimeResources>(StringComparer.Ordinal);

        RuntimeResources ResourcesFor(string user) => resourcesByUser.GetOrAdd(user, _ =>
            DevOpsResources.Build(provider, user, memoryBackend: sharedBackend, onViolation: onViolation,
                loggerFactory: loggerFactory));
        Application AppFor(string user) => apps.GetOrAdd(user, _ =>
        {
            var resources = ResourcesFor(user);
            return DevOpsFlow.BuildApplication(resources, trace);
        });
        Chat ChatFor(string user) => chats.GetOrAdd(user, _ =>
        {
            var resources = ResourcesFor(user);
            var app = AppFor(user);
            return new Chat(app, new ChatConfig
            {
                Store = sessions,
                SeedFactory = (message, sessionId) => DevOpsChat.Seed(message, sessionId, resources),
                PendingAnswerFactory = DevOpsChat.PendingAnswer,
                ReplyFactory = DevOpsChat.Reply,
                DataFactory = DevOpsChat.State,
                HistoryFactory = DevOpsChat.State,
                Memory = new ChatMemory
                {
                    MessageTypes = [typeof(UserMsg), typeof(ChatReply)],
                    Keep = 500,
                },
            });
        });

        web.MapReactifact(AppFor(AdminUser), options =>
        {
            options.TraceStore = trace;
            options.IncludeTrace = true;
            options.TraceColumns =
            [
                new TraceColumn
                {
                    Label = "Question",
                    Agent = "route",
                    Type = ArtifactTypes.IdOf(typeof(UserMsg)),
                    Field = "text",
                    Direction = TraceColumnDirection.Read,
                    EventArtifact = true,
                    Scope = TraceColumnScope.RelatedRun,
                    Follow = TraceColumnFollow.ResumedQuestion,
                },
                new TraceColumn
                {
                    Label = "Pending",
                    Type = ArtifactTypes.IdOf(typeof(PendingQuestion)),
                    Field = "question",
                    Direction = TraceColumnDirection.Write,
                },
                new TraceColumn
                {
                    Label = "User reply",
                    Type = ArtifactTypes.IdOf(typeof(PendingQuestion)),
                    Field = "resolution",
                    Direction = TraceColumnDirection.Read,
                    Scope = TraceColumnScope.RelatedRun,
                    Follow = TraceColumnFollow.AnsweredQuestion,
                },
                new TraceColumn
                {
                    Label = "Answer",
                    Type = ArtifactTypes.IdOf(typeof(ChatReply)),
                    Field = "text",
                    Scope = TraceColumnScope.Session,
                },
            ];
        });

        web.MapOnlineEval(DevOpsOnlineEval.BuildEvaluator(trace));
        web.MapPost("/chat", (Delegate)((HttpContext context) => HandleChatAsync(context, ChatFor, sessions)));
        web.MapPost("/chat/stream", (Delegate)((HttpContext context) => HandleChatStreamAsync(context, ChatFor, sessions)));
        web.MapPost("/api/chat", (Delegate)((HttpContext context) => HandleChatAsync(context, ChatFor, sessions)));
        web.MapPost("/api/chat/stream", (Delegate)((HttpContext context) => HandleChatStreamAsync(context, ChatFor, sessions)));
        web.MapGet("/chat/history/{sessionId}", (string sessionId, HttpContext context) =>
        {
            var user = ResolveUser(context, out var failure);
            return failure ?? HandleLegacyHistory(sessions, sessionId);
        });
        web.MapGet("/api/runs/{sessionId}", (string sessionId, HttpContext context) =>
            HandleRunHistoryAsync(context, ChatFor, sessionId));
        web.MapDelete("/api/runs/{sessionId}", (string sessionId, HttpContext context) =>
            HandleDeleteRunAsync(context, ChatFor, sessionId));
        web.MapGet("/runs/{sessionId}", (string sessionId, HttpContext context) =>
            HandleRunHistoryAsync(context, ChatFor, sessionId));
        web.MapDelete("/runs/{sessionId}", (string sessionId, HttpContext context) =>
            HandleDeleteRunAsync(context, ChatFor, sessionId));
        web.MapGet("/health", () => Results.Json(new Dictionary<string, object?> { ["ok"] = true }));
        web.MapGet("/api/health", () => Results.Json(new Dictionary<string, object?> { ["ok"] = true }));

        var webRoot = Path.Combine(AppContext.BaseDirectory, "devops-web");
        if (Directory.Exists(webRoot))
        {
            var files = new PhysicalFileProvider(webRoot);
            web.UseDefaultFiles(new DefaultFilesOptions { FileProvider = files });
            web.UseStaticFiles(new StaticFileOptions { FileProvider = files });
        }
        return web;
    }

    private static string? ResolveUser(HttpContext context, out IResult? failure)
    {
        failure = null;
        var user = context.Request.Headers["X-User"].FirstOrDefault() ?? AdminUser;
        if (DevOpsPolicy.Principals.ContainsKey(user))
        {
            return user;
        }
        context.Response.Headers["X-Allowed-Users"] = string.Join(", ", DevOpsPolicy.Principals.Keys.OrderBy(key => key, StringComparer.Ordinal));
        failure = Results.Json(new Dictionary<string, object?>
        {
            ["error"] = $"unknown devops user '{user}'",
        }, JsonDefaults.Options, statusCode: StatusCodes.Status401Unauthorized);
        return null;
    }

    private static async Task<IResult> HandleChatAsync(
        HttpContext context,
        Func<string, Chat> chatFor,
        ISessionStore sessions)
    {
        var user = ResolveUser(context, out var failure);
        if (failure is not null)
        {
            return failure;
        }
        var (request, error) = await ReadChatRequestAsync(context).ConfigureAwait(false);
        if (request is null || error is not null)
        {
            return Results.Json(new Dictionary<string, object?> { ["error"] = error ?? "invalid request" },
                JsonDefaults.Options, statusCode: StatusCodes.Status400BadRequest);
        }
        var sid = request.Value.SessionId ?? Guid.NewGuid().ToString("N");
        var turn = await chatFor(user!).InvokeAsync(request.Value.Message, sid, context.RequestAborted)
            .ConfigureAwait(false);
        return Results.Json(new Dictionary<string, object?>
        {
            ["sessionId"] = turn.SessionId,
            ["reply"] = turn.Reply,
            ["waiting"] = turn.Waiting,
            ["pendingQuestion"] = turn.PendingQuestion,
            ["hash"] = turn.Hash,
            ["outcome"] = turn.Outcome.ToString(),
            ["data"] = turn.Data,
        }, JsonDefaults.Options);
    }

    private static async Task<IResult> HandleChatStreamAsync(
        HttpContext context,
        Func<string, Chat> chatFor,
        ISessionStore sessions)
    {
        var user = ResolveUser(context, out var failure);
        if (failure is not null)
        {
            return failure;
        }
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
            await foreach (var item in chatFor(user!).StreamAsync(request.Value.Message, sid, context.RequestAborted)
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
                                ["source_kind"] = item.SourceKind,
                                ["data"] = item.Data.Count == 0 ? null : item.Data,
                            }, context.RequestAborted).ConfigureAwait(false);
                        break;
                    case ChatEventKind.Message:
                        if (item.Result is { } result)
                        {
                            await WriteSseAsync(context.Response, "message", new Dictionary<string, object?>
                            {
                                ["session_id"] = result.SessionId,
                                ["reply"] = result.Reply,
                                ["waiting"] = result.Waiting,
                                ["pending_question"] = result.PendingQuestion,
                                ["hash"] = result.Hash,
                                ["outcome"] = result.Outcome.ToString(),
                                ["data"] = result.Data,
                            }, context.RequestAborted).ConfigureAwait(false);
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

    private static IResult HandleLegacyHistory(ISessionStore sessions, string sessionId)
    {
        var saved = sessions.Load(sessionId);
        if (saved is null)
        {
            return Results.NotFound();
        }
        var artifacts = saved.ListAll().Select(artifact => new Dictionary<string, object?>
        {
            ["id"] = artifact.Id,
            ["type"] = ArtifactTypes.IdOf(artifact.DataType),
            ["version"] = artifact.Version,
            ["sha256"] = artifact.ContentHash,
            ["data"] = JsonSerializer.SerializeToElement(artifact.Data, artifact.DataType, JsonDefaults.Options),
        }).ToArray();
        return Results.Json(new Dictionary<string, object?>
        {
            ["sessionId"] = sessionId,
            ["artifacts"] = artifacts,
        }, JsonDefaults.Options);
    }

    private static async Task<IResult> HandleRunHistoryAsync(
        HttpContext context,
        Func<string, Chat> chatFor,
        string sessionId)
    {
        var user = ResolveUser(context, out var failure);
        if (failure is not null)
        {
            return failure;
        }
        var state = await chatFor(user!).HistoryAsync(sessionId, context.RequestAborted).ConfigureAwait(false);
        return Results.Json(state ?? new Dictionary<string, object?>
        {
            ["messages"] = Array.Empty<object>(),
            ["waiting"] = false,
            ["pendingQuestion"] = null,
            ["last"] = null,
        }, JsonDefaults.Options);
    }

    private static async Task<IResult> HandleDeleteRunAsync(
        HttpContext context,
        Func<string, Chat> chatFor,
        string sessionId)
    {
        var user = ResolveUser(context, out var failure);
        if (failure is not null)
        {
            return failure;
        }
        await chatFor(user!).DeleteSessionAsync(sessionId, context.RequestAborted).ConfigureAwait(false);
        return Results.Json(new Dictionary<string, object?> { ["ok"] = true }, JsonDefaults.Options);
    }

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
