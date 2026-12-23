using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging;
using Reactifact;
using Reactifact.AspNetCore;

namespace Reactifact.Support;

public static class SupportServer
{
    public static WebApplication BuildWebApplication(
        string? dataDir = null,
        Reactifact.AI.ILLMProvider? provider = null,
        ISessionStore? store = null,
        ITraceStore? traceStore = null,
        string? url = null)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        if (url is not null)
        {
            builder.WebHost.UseUrls(url);
        }
        var web = builder.Build();
        var trace = traceStore ?? new InMemoryTraceStore();
        var app = SupportFlow.BuildApplication(dataDir, provider, traces: true, traceStore: trace);
        var sessions = store ?? new InMemorySessionStore();
        web.MapReactifact(app, options =>
        {
            options.TraceStore = trace;
            options.IncludeTrace = true;
        });
        web.MapReactifactChat(app, new ReactifactChatOptions
        {
            Store = sessions,
            SeedFactory = message => SupportChat.Seed(message),
            ReplyFactory = result => SupportChat.Reply(result),
            DataFactory = result => SupportChat.State(result),
            PendingAnswerFactory = (message, answerTypeId) => SupportChat.PendingAnswer(message, answerTypeId),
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
