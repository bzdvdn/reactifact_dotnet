using System.Collections.Concurrent;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging;
using Reactifact;
using Reactifact.AI;
using Reactifact.AspNetCore;
using Reactifact.Logging;

namespace Reactifact.DevOps;

/// <summary>HTTP host for the DevOps assistant: per-user resources, chat SSE, traces and contracts.</summary>
public static partial class DevOpsServer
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
            return DevOpsAssistant.CreateChat(app, sessions, resources);
        });

        web.MapReactifactDashboard(AppFor(AdminUser), options =>
        {
            options.TraceStore = trace;
            options.IncludeTrace = true;
            options.TraceColumns = BuildTraceColumns();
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

    /// <summary>Trace columns shared by the DevOps dashboard and the Workspaces example.</summary>
    public static IReadOnlyList<TraceColumn> BuildTraceColumns() =>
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
}
