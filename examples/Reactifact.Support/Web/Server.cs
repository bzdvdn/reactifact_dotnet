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

namespace Reactifact.Support;

/// <summary>HTTP host for the Northstar support assistant (chat, receipt endpoint, dashboard).</summary>
public static partial class SupportServer
{
    public static WebApplication BuildWebApplication(
        string? dataDir = null,
        ILLMProvider? provider = null,
        ISessionStore? store = null,
        ITraceStore? traceStore = null,
        string? url = null,
        bool detectEnvironment = true)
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
            var configured = ReadLLMSpec(builder.Configuration);
            var spec = configured is null ? null : LLMSpec.DetectEnvironment() ?? configured;
            spec ??= LLMSpec.DetectEnvironment();
            provider = spec?.Build(onError: error =>
                Console.Error.WriteLine($"LLM unavailable ({error.Reason}); using deterministic prose."));
        }
        var web = builder.Build();
        var loggerFactory = web.Services.GetRequiredService<ILoggerFactory>();
        var trace = traceStore ?? new InMemoryTraceStore();
        var app = SupportFlow.BuildApplication(dataDir, provider, traces: true, traceStore: trace,
            loggerFactory: loggerFactory);
        var sessions = store ?? new InMemorySessionStore();
        web.MapReactifactDashboard(app, options =>
        {
            options.TraceStore = trace;
            options.IncludeTrace = true;
            options.TraceColumns = TraceColumns.Chat();
        });
        web.MapReactifactChat(app, new ReactifactChatOptions
        {
            Store = sessions,
            SeedFactory = message => SupportChat.Seed(message),
            ReplyFactory = result => SupportChat.Reply(result),
            DataFactory = result => SupportChat.State(result),
            PendingAnswerFactory = (message, answerTypeId) => SupportChat.PendingAnswer(message, answerTypeId),
        });
        web.MapGet("/api/support/receipt/{sessionId}", async (string sessionId, CancellationToken cancellationToken) =>
        {
            Context? session = sessions is IAsyncSessionStore asyncStore
                ? await asyncStore.LoadAsync(sessionId, cancellationToken).ConfigureAwait(false)
                : sessions.Load(sessionId);
            if (session is null)
            {
                return Results.NotFound();
            }
            var reply = SupportReceipt.LatestReply(session);
            if (reply is null)
            {
                return Results.NotFound();
            }
            return Results.Json(SupportReceipt.Build(session, reply), JsonDefaults.Options);
        });
        web.MapGet("/health", () => Results.Json(new { ok = true }));
        var webRoot = Path.Combine(AppContext.BaseDirectory, "support-web");
        if (Directory.Exists(webRoot))
        {
            var files = new PhysicalFileProvider(webRoot);
            web.UseDefaultFiles(new DefaultFilesOptions { FileProvider = files });
            web.UseStaticFiles(new StaticFileOptions { FileProvider = files });
        }
        return web;
    }
}
