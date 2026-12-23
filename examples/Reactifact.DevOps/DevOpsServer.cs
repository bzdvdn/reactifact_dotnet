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

namespace Reactifact.DevOps;

public static class DevOpsChat
{
    public static object Seed(string message) => new UserRequest(message);

    public static string Reply(RunResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        var pending = result.Context.LatestPendingQuestion();
        if (pending is not null)
        {
            return pending.Data.Question;
        }
        return result.Context.Latest<FinalReply>()?.Data.Text ?? "";
    }

    public static object? PendingAnswer(string message, string answerTypeId)
    {
        if (!string.Equals(answerTypeId, ArtifactTypes.IdOf<ToolApprovalAnswer>(), StringComparison.Ordinal))
        {
            return null;
        }
        var lower = message.Trim().ToLowerInvariant();
        if (lower.Length == 0)
        {
            return null;
        }
        if (lower.Contains("no", StringComparison.Ordinal) ||
            lower.Contains("deny", StringComparison.Ordinal) ||
            lower.Contains("reject", StringComparison.Ordinal) ||
            lower.Contains("decline", StringComparison.Ordinal))
        {
            return new ToolApprovalAnswer(false, message);
        }
        if (lower.Contains("yes", StringComparison.Ordinal) ||
            lower.Contains("approve", StringComparison.Ordinal) ||
            lower.Contains("ok", StringComparison.Ordinal) ||
            lower.Contains("confirm", StringComparison.Ordinal) ||
            lower.Contains("allow", StringComparison.Ordinal))
        {
            return new ToolApprovalAnswer(true, message);
        }
        return null;
    }

    public static object? State(RunResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        var context = result.Context;
        var messages = new List<Dictionary<string, object?>>();
        foreach (var artifact in context.ListAll())
        {
            switch (artifact.Data)
            {
                case UserRequest request:
                    messages.Add(new Dictionary<string, object?> { ["role"] = "user", ["text"] = request.Text });
                    break;
                case FinalReply reply:
                    messages.Add(new Dictionary<string, object?> { ["role"] = "assistant", ["text"] = reply.Text });
                    break;
            }
        }
        var report = context.Latest<InvestigationReport>()?.Data;
        var pending = context.LatestPendingQuestion();
        if (pending is not null)
        {
            messages.Add(new Dictionary<string, object?>
            {
                ["role"] = "assistant",
                ["text"] = pending.Data.Question,
                ["waiting"] = true,
            });
        }
        return new Dictionary<string, object?>
        {
            ["messages"] = messages,
            ["waiting"] = pending is not null,
            ["last"] = report is null ? null : new Dictionary<string, object?>
            {
                ["domain"] = report.Domain,
                ["question"] = report.Question,
                ["summary"] = report.Summary,
                ["evidence"] = report.Evidence,
            },
        };
    }
}

public static class DevOpsServer
{
    public static WebApplication BuildWebApplication(
        string? url = "http://127.0.0.1:5081",
        IServiceProvider? services = null,
        ISessionStore? store = null,
        ITraceStore? traceStore = null,
        ILLMProvider? provider = null,
        bool detectEnvironment = true)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        AddLocalAppSettings(builder);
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
        var owned = services ?? DevOpsFlow.BuildServices();
        var trace = traceStore ?? new InMemoryTraceStore();
        var app = provider is null
            ? DevOpsFlow.BuildApplication(owned, trace)
            : DevOpsFlow.BuildAgentApplication(owned, provider, trace);
        var sessions = store ?? new InMemorySessionStore();
        web.MapReactifact(app, options =>
        {
            options.TraceStore = trace;
            options.IncludeTrace = true;
            options.TraceColumns =
            [
                new TraceColumn
                {
                    Label = "Domain",
                    Field = "domain",
                    Direction = TraceColumnDirection.Write,
                    Type = ArtifactTypes.IdOf(typeof(InvestigationReport)),
                },
                new TraceColumn
                {
                    Label = "Summary",
                    Field = "summary",
                    Direction = TraceColumnDirection.Write,
                    Type = ArtifactTypes.IdOf(typeof(InvestigationReport)),
                },
            ];
        });
        web.MapReactifactChat(app, new ReactifactChatOptions
        {
            Store = sessions,
            SeedFactory = message => DevOpsChat.Seed(message),
            ReplyFactory = result => DevOpsChat.Reply(result),
            DataFactory = result => DevOpsChat.State(result),
            PendingAnswerFactory = (message, answerTypeId) => DevOpsChat.PendingAnswer(message, answerTypeId),
        });
        web.MapGet("/health", () => Results.Json(new { ok = true }));
        var webRoot = Path.Combine(AppContext.BaseDirectory, "devops-web");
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
