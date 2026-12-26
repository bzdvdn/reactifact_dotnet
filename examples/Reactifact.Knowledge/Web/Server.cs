using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging;
using Reactifact;
using Reactifact.AI;
using Reactifact.AspNetCore;
using Reactifact.Knowledge;
using Reactifact.Knowledge.AspNetCore;
using Reactifact.Logging;

namespace Reactifact.KnowledgeExample;

/// <summary>ASP.NET host for the knowledge example: chat SSE, traces, contracts and /knowledge status.</summary>
public static partial class KnowledgeServer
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

        web.MapReactifactDashboard(app, options =>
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
        web.MapKnowledge(backend.DocStore, backend.Pipeline.Index, backend.Ledger,
            prefix: "/knowledge", mapRootApi: true);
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
}
