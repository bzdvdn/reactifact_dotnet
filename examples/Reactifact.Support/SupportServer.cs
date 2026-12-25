using Microsoft.Extensions.DependencyInjection;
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

namespace Reactifact.Support;

public static class SupportServer
{
    public static WebApplication BuildWebApplication(
        string? dataDir = null,
        Reactifact.AI.ILLMProvider? provider = null,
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
