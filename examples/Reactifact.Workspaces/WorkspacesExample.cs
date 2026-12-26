using System.Text;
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
using Reactifact.DevOps;
using Reactifact.Logging;
using Reactifact.Sqlite;
using DevOpsChatReply = Reactifact.DevOps.ChatReply;

namespace Reactifact.WorkspacesExample;

/// <summary>
/// Two independent applications (`research` and `ops`) in one ASP.NET Core
/// process with one shared trace store and workspace-scoped dashboards.
/// </summary>
public static class WorkspacesExample
{
    /// <summary>Offline response used when no LLM provider is configured.</summary>
    public const string OfflineReply =
        "No model is configured. Set OPENROUTER_API_KEY, or OPENAI_BASE_URL + OPENAI_API_KEY, to enable the research model.";

    /// <summary>System prompt for the research workspace.</summary>
    public const string ResearchSystem = WorkspacesPrompts.ResearchSystem;

    /// <summary>Runs the CLI demo (default) or hosts the web app (<c>web</c>).</summary>
    public static async Task<int> RunAsync(string[] args, TextWriter output, TextWriter error)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);
        if (args.Contains("--help", StringComparer.OrdinalIgnoreCase) || args.Contains("-h", StringComparer.OrdinalIgnoreCase))
        {
            await output.WriteLineAsync("""
                Reactifact.Workspaces — two domains, one process, one trace store

                Usage:
                  dotnet run --project examples/Reactifact.Workspaces              # CLI demo
                  dotnet run --project examples/Reactifact.Workspaces -- web       # web on :5083
                  dotnet run --project examples/Reactifact.Workspaces -- web --url=http://127.0.0.1:5090 --data=.workspaces
                """).ConfigureAwait(false);
            return 0;
        }
        if (args.Contains("web", StringComparer.OrdinalIgnoreCase) || args.Contains("--web", StringComparer.OrdinalIgnoreCase))
        {
            var url = args.FirstOrDefault(argument => argument.StartsWith("--url=", StringComparison.Ordinal))?[6..]
                      ?? "http://127.0.0.1:5083";
            var dataDir = args.FirstOrDefault(argument => argument.StartsWith("--data=", StringComparison.Ordinal))?[7..];
            await using var web = BuildWebApplication(url, dataDir);
            await output.WriteLineAsync($"Reactifact workspaces: {url}").ConfigureAwait(false);
            await output.WriteLineAsync("Workspaces: /research/  /ops/  (dashboards: /research/traces, /ops/traces)").ConfigureAwait(false);
            await web.RunAsync().ConfigureAwait(false);
            return 0;
        }
        var traceStore = new InMemoryTraceStore();
        var researchApp = BuildResearchApplication(null, traceStore);
        var opsResources = DevOpsResources.Build(memoryBackend: new InMemoryKeyValueStore());
        var opsApp = BuildOpsApplication(opsResources, traceStore);
        var research = await researchApp.RunAsync(new ResearchQuestion("Summarize the architecture decision", "demo")).ConfigureAwait(false);
        var ops = await opsApp.RunAsync(new UserMsg("pods are crashlooping in production", "admin1:demo")).ConfigureAwait(false);
        await output.WriteLineAsync("workspaces — two domains, one process, one trace store\n").ConfigureAwait(false);
        await output.WriteLineAsync($"[research] reply: {research.Latest<ResearchReply>()?.Data.Text}").ConfigureAwait(false);
        await output.WriteLineAsync($"[research] trace: {research.Trace?.Id} scope={research.Trace?.Scope}").ConfigureAwait(false);
        await output.WriteLineAsync($"[ops] reply: {ops.Latest<DevOpsChatReply>()?.Data.Text}").ConfigureAwait(false);
        await output.WriteLineAsync($"[ops] trace: {ops.Trace?.Id} scope={ops.Trace?.Scope}").ConfigureAwait(false);
        await output.WriteLineAsync($"\nshared trace store: {traceStore.List().Count} run(s)").ConfigureAwait(false);
        await output.WriteLineAsync($"research-only view: {new ScopedTraceStore(traceStore, "research").List().Count}, ops-only view: {new ScopedTraceStore(traceStore, "ops").List().Count}")
            .ConfigureAwait(false);
        return 0;
    }

    /// <summary>Builds the research workspace flow.</summary>
    public static Flow BuildResearchFlow()
    {
        var flow = new Flow("research");
        var question = flow.Input<ResearchQuestion>();
        var answer = flow.Node<ResearchReply>(
            "research_answer",
            WorkspacesSteps.ResearchAnswer,
            Inputs.Of(("question", question)));
        flow.Output(answer);
        return flow;
    }

    /// <summary>Builds the research application with the <c>research</c> trace scope.</summary>
    public static Application BuildResearchApplication(ILLMProvider? provider, ITraceStore? traceStore)
    {
        var resources = new RuntimeResources();
        if (provider is not null)
        {
            resources.Register<ILLMProvider>(provider);
        }
        return BuildResearchFlow().BuildApplication(new RunConfig
        {
            Resources = resources,
            Traces = true,
            TraceStore = traceStore,
            Budget = new Budget { MaxRuns = 20 },
        }).WithResourceContext(new ResourceContext
        {
            Request = new Dictionary<string, object?> { ["scope"] = "research", ["workspace_id"] = "research" },
        });
    }

    /// <summary>Builds the ops application (DevOps flow) with the <c>ops</c> trace scope.</summary>
    public static Application BuildOpsApplication(RuntimeResources resources, ITraceStore? traceStore) =>
        DevOpsFlow.BuildApplication(resources, traceStore).WithResourceContext(new ResourceContext
        {
            Request = new Dictionary<string, object?> { ["scope"] = "ops", ["workspace_id"] = "ops" },
        });

    /// <summary>Builds the web app with scoped dashboards and chat endpoints for both workspaces.</summary>
    public static WebApplication BuildWebApplication(
        string? url = "http://127.0.0.1:5083",
        string? dataDir = null,
        ILLMProvider? provider = null,
        bool detectEnvironment = true,
        ITraceStore? sharedTraceStore = null,
        string? adminUser = null,
        string? adminPassword = null,
        string? traceStoreConnectionString = null)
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
            var spec = ReadLLMSpec(builder.Configuration) ?? LLMSpec.DetectEnvironment();
            provider = spec?.Build(onError: failure =>
                Console.Error.WriteLine($"LLM unavailable ({failure.Reason}); using offline/fallback replies."));
        }
        var web = builder.Build();
        var loggerFactory = web.Services.GetRequiredService<ILoggerFactory>();
        var connectionString = traceStoreConnectionString
                               ?? Environment.GetEnvironmentVariable("TRACES_DSN")
                               ?? Environment.GetEnvironmentVariable("REACTIFACT_TRACES_POSTGRES");
        var sharedTrace = sharedTraceStore
                          ?? (!string.IsNullOrWhiteSpace(connectionString)
                              ? new Reactifact.Postgres.PostgresTraceStore(
                                  WorkspacesAdmin.NormalizePostgresConnectionString(connectionString))
                              : dataDir is null
                                  ? new InMemoryTraceStore()
                                  : new SqliteTraceStore(Path.Combine(dataDir, "traces.db")));
        var dataRoot = dataDir is null ? null : Path.GetFullPath(dataDir);
        var researchApp = BuildResearchApplication(provider, sharedTrace);
        var opsResources = dataRoot is null
            ? DevOpsResources.Build(provider, "admin1", memoryBackend: new InMemoryKeyValueStore(), loggerFactory: loggerFactory)
            : DevOpsResources.Build(provider, "admin1", memoryDir: Path.Combine(dataRoot, "ops-memory"), loggerFactory: loggerFactory);
        var opsApp = BuildOpsApplication(opsResources, sharedTrace);
        var researchTraces = new ScopedTraceStore(sharedTrace, "research");
        var opsTraces = new ScopedTraceStore(sharedTrace, "ops");
        ISessionStore researchSessions = dataRoot is null
            ? new InMemorySessionStore()
            : new FileSessionStore(Path.Combine(dataRoot, "sessions", "research"));
        ISessionStore opsSessions = dataRoot is null
            ? new InMemorySessionStore()
            : new FileSessionStore(Path.Combine(dataRoot, "sessions", "ops"));

        web.MapReactifactDashboard(researchApp, options =>
        {
            options.PathPrefix = "/research";
            options.DashboardId = "research";
            options.TraceStore = researchTraces;
            options.IncludeTrace = true;
            options.TraceColumns =
            [
                new TraceColumn
                {
                    Label = "Question",
                    Type = ArtifactTypes.IdOf(typeof(ResearchQuestion)),
                    Field = "text",
                    Scope = TraceColumnScope.Session,
                },
                new TraceColumn
                {
                    Label = "Answer",
                    Type = ArtifactTypes.IdOf(typeof(ResearchReply)),
                    Field = "text",
                    Scope = TraceColumnScope.Session,
                },
            ];
        });
        web.MapReactifactDashboard(opsApp, options =>
        {
            options.PathPrefix = "/ops";
            options.DashboardId = "ops";
            options.TraceStore = opsTraces;
            options.IncludeTrace = true;
            options.TraceColumns = DevOpsServer.BuildTraceColumns();
        });
        web.MapReactifactChat(researchApp, new ReactifactChatOptions
        {
            PathPrefix = "/research",
            Store = researchSessions,
            SeedFactory = message => new ResearchQuestion(message),
            ReplyFactory = result => result.Context.Latest<ResearchReply>()?.Data.Text
                                      ?? result.Context.Latest<DevOpsChatReply>()?.Data.Text
                                      ?? "No research reply.",
            DataFactory = ResearchState,
            HistoryFactory = ResearchHistory,
        });
        web.MapReactifactChat(opsApp, new ReactifactChatOptions
        {
            PathPrefix = "/ops",
            Store = opsSessions,
            SeedFactory = message => DevOpsChat.Seed(message, "ops", opsResources),
            ReplyFactory = DevOpsChat.Reply,
            PendingAnswerFactory = DevOpsChat.PendingAnswer,
            DataFactory = result => DevOpsChat.State(result.Context),
            HistoryFactory = context => DevOpsChat.State(context),
        });
        var resolvedAdminUser = adminUser ?? Environment.GetEnvironmentVariable("TRACE_USER");
        var resolvedAdminPassword = adminPassword ?? Environment.GetEnvironmentVariable("TRACE_PASSWORD");
        var adminEnabled = !string.IsNullOrWhiteSpace(resolvedAdminUser) &&
                           !string.IsNullOrWhiteSpace(resolvedAdminPassword);
        if (adminEnabled)
        {
            web.Use(async (context, next) =>
            {
                if (context.Request.Path.StartsWithSegments("/admin") &&
                    !WorkspacesAdmin.IsAuthorized(context, resolvedAdminUser!, resolvedAdminPassword!))
                {
                    context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                    context.Response.Headers.WWWAuthenticate = "Basic realm=\"reactifact admin\"";
                    return;
                }
                await next().ConfigureAwait(false);
            });
            web.MapReactifactTracePages(
                sharedTrace,
                prefix: "/admin",
                title: "All workspace traces",
                dashboardId: "admin",
                requireAuthorization: false);
        }
        web.MapGet("/", () => Results.Content(RenderLandingPage(adminEnabled), "text/html; charset=utf-8"));
        web.MapGet("/research/", () => Results.Content(RenderWorkspacePage("research"), "text/html; charset=utf-8"));
        web.MapGet("/ops/", () => Results.Content(RenderWorkspacePage("ops"), "text/html; charset=utf-8"));
        web.MapGet("/health", () => Results.Json(new Dictionary<string, object?> { ["ok"] = true }));
        return web;
    }

    private static object ResearchState(RunResult result)
    {
        var context = result.Context;
        var messages = new List<Dictionary<string, object?>>();
        foreach (var artifact in context.ListAll())
        {
            switch (artifact.Data)
            {
                case ResearchQuestion question:
                    messages.Add(new Dictionary<string, object?> { ["role"] = "user", ["text"] = question.Text });
                    break;
                case ResearchReply reply:
                    messages.Add(new Dictionary<string, object?> { ["role"] = "assistant", ["text"] = reply.Text });
                    break;
            }
        }
        return new Dictionary<string, object?>
        {
            ["messages"] = messages,
            ["reply"] = context.Latest<ResearchReply>()?.Data.Text ?? "",
            ["workspace"] = "research",
            ["scope"] = "research",
        };
    }

    private static object ResearchHistory(IReadOnlyContext context) => new Dictionary<string, object?>
    {
        ["messages"] = context.ListAll().Select(artifact => artifact.Data switch
        {
            ResearchQuestion question => (object)new Dictionary<string, object?> { ["role"] = "user", ["text"] = question.Text },
            ResearchReply reply => new Dictionary<string, object?> { ["role"] = "assistant", ["text"] = reply.Text },
            _ => new Dictionary<string, object?> { ["role"] = "context", ["type"] = artifact.TypeId },
        }).ToArray(),
        ["workspace"] = "research",
    };

    private static string RenderLandingPage(bool adminEnabled = false) => adminEnabled
        ? """
          <!doctype html><html lang="en"><head><meta charset="utf-8">
          <meta name="viewport" content="width=device-width, initial-scale=1"><title>reactifact workspaces</title>
          <style>body{margin:0;background:#10151a;color:#e6edf3;font:15px/1.55 system-ui,sans-serif}
          main{max-width:820px;margin:0 auto;padding:48px 20px}h1{margin:0 0 6px}p{color:#8b98a5}
          .grid{display:grid;gap:14px}.card{display:flex;flex-direction:column;gap:6px;padding:18px;border:1px solid #26313c;border-radius:14px;background:#182129;color:inherit;text-decoration:none}
          .card:hover{border-color:#ff9d5c}.card b{color:#ff9d5c;font-size:17px}.card em{color:#8b98a5;font-style:normal;font-size:12.5px}
          a.small{color:#ff9d5c;font-size:12.5px;text-decoration:none;margin-right:14px}</style></head><body><main>
          <h1>reactifact workspaces</h1><p>Two applications, one process, one trace store, isolated dashboards.</p>
          <div class="grid">
          <a class="card" href="/research/"><b>Research</b><span>Docs and knowledge questions with citations when available.</span><em>scope: research</em></a>
          <div><a class="small" href="/research/traces">traces</a><a class="small" href="/research/contracts">contracts</a></div>
          <a class="card" href="/ops/"><b>Ops</b><span>k8s / GitLab / Ansible triage with read-only tools and HITL.</span><em>scope: ops</em></a>
          <div><a class="small" href="/ops/traces">traces</a><a class="small" href="/ops/contracts">contracts</a></div>
          <div><a class="small" href="/admin/traces">all traces (admin)</a></div>
          </div></main></body></html>
          """
        : """
          <!doctype html><html lang="en"><head><meta charset="utf-8">
          <meta name="viewport" content="width=device-width, initial-scale=1"><title>reactifact workspaces</title>
          <style>body{margin:0;background:#10151a;color:#e6edf3;font:15px/1.55 system-ui,sans-serif}
          main{max-width:820px;margin:0 auto;padding:48px 20px}h1{margin:0 0 6px}p{color:#8b98a5}
          .grid{display:grid;gap:14px}.card{display:flex;flex-direction:column;gap:6px;padding:18px;border:1px solid #26313c;border-radius:14px;background:#182129;color:inherit;text-decoration:none}
          .card:hover{border-color:#ff9d5c}.card b{color:#ff9d5c;font-size:17px}.card em{color:#8b98a5;font-style:normal;font-size:12.5px}
          a.small{color:#ff9d5c;font-size:12.5px;text-decoration:none;margin-right:14px}</style></head><body><main>
          <h1>reactifact workspaces</h1><p>Two applications, one process, one trace store, isolated dashboards.</p>
          <div class="grid">
          <a class="card" href="/research/"><b>Research</b><span>Docs and knowledge questions with citations when available.</span><em>scope: research</em></a>
          <div><a class="small" href="/research/traces">traces</a><a class="small" href="/research/contracts">contracts</a></div>
          <a class="card" href="/ops/"><b>Ops</b><span>k8s / GitLab / Ansible triage with read-only tools and HITL.</span><em>scope: ops</em></a>
          <div><a class="small" href="/ops/traces">traces</a><a class="small" href="/ops/contracts">contracts</a></div>
          </div></main></body></html>
          """;

    private static string RenderWorkspacePage(string workspace)
    {
        var title = workspace == "research" ? "Research" : "Ops";
        var blurb = workspace == "research"
            ? "Docs and knowledge questions with citations when available."
            : "k8s / GitLab / Ansible triage with read-only tools and HITL.";
        return $$"""
            <!doctype html><html lang="en"><head><meta charset="utf-8">
            <meta name="viewport" content="width=device-width, initial-scale=1"><title>{{title}}</title>
            <style>body{margin:0;background:#10151a;color:#e6edf3;font:15px/1.55 system-ui,sans-serif}
            main{max-width:820px;margin:0 auto;padding:48px 20px}h1{margin:0 0 6px}p,a{color:#ff9d5c}
            textarea{width:100%;min-height:80px;background:#182129;color:#e6edf3;border:1px solid #26313c;border-radius:10px;padding:10px;font:inherit}
            button{padding:9px 16px;border:0;border-radius:8px;background:#ff9d5c;color:#10151a;font-weight:650;cursor:pointer}
            pre{white-space:pre-wrap;background:#182129;border:1px solid #26313c;border-radius:10px;padding:14px}</style></head><body><main>
            <h1>{{title}}</h1><p>{{blurb}}</p>
            <p><a href="/">← workspaces</a> · <a href="/{{workspace}}/traces">traces</a> · <a href="/{{workspace}}/contracts">contracts</a></p>
            <textarea id="message" placeholder="Ask something…"></textarea><br><br>
            <button id="send">Send</button>
            <pre id="answer"></pre>
            <script>
            const base = '/{{workspace}}';
            document.getElementById('send').onclick = async () => {
              const message = document.getElementById('message').value.trim(); if (!message) return;
              const response = await fetch(base + '/api/chat', {method:'POST',headers:{'Content-Type':'application/json'},
                body: JSON.stringify({session_id:'web', message})});
              const data = await response.json();
              document.getElementById('answer').textContent = data.reply || data.error || JSON.stringify(data);
            };
            </script></main></body></html>
            """;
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
