using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Reactifact;
using Reactifact.AI;
using Reactifact.AspNetCore;
using Reactifact.Logging;
using Reactifact.Sqlite;

namespace Reactifact.StarterAppExample;

/// <summary>
/// Copy-pasteable multi-shape app: one ASP.NET Core process exposing
/// structured LLM call, RAG over local docs, HITL tool agent, session-persisted
/// chat and trace dashboard, with honest offline fallbacks when no provider is configured.
/// </summary>
public static class StarterAppExample
{
    /// <summary>Offline reply shown by chat and ask modes when no provider is configured.</summary>
    public const string OfflineReply =
        "No model configured. Set OPENROUTER_API_KEY, or OPENAI_BASE_URL + OPENAI_API_KEY, in .env — or use the offline 'rag' mode, which still cites your documents.";

    /// <summary>System prompt for RAG answers.</summary>
    public const string RagSystem =
        "Answer the question using only the provided sources. Cite sources by their locator when you use them. If the sources do not contain the answer, say so plainly — do not invent facts.";

    /// <summary>Builds the structured one-call flow.</summary>
    public static Flow BuildStructuredFlow()
    {
        var flow = new Flow("starter-structured");
        var question = flow.Input<Question>();
        var answer = flow.Node<AnswerBody>(
            "answer",
            async ctx =>
            {
                var q = ctx.Get<Question>("question").Data.Text;
                var provider = ctx.Resources.TryGet<ILLMProvider>();
                if (provider is null)
                {
                    return new AnswerBody(OfflineReply);
                }
                try
                {
                    var body = await StructuredLLM.CompleteAsync<AnswerBody>(
                        provider,
                        new LLMRequest
                        {
                            SystemPrompt = "Answer the user's question in one short sentence.",
                            Messages = [LLMMessage.User(q)],
                        },
                        cancellationToken: ctx.CancellationToken).ConfigureAwait(false);
                    return body;
                }
                catch (Exception ex) when (ex is LLMStructuredOutputException or LLMProviderException or HttpRequestException or InvalidOperationException)
                {
                    return new AnswerBody(OfflineReply);
                }
            },
            Inputs.Of(("question", question)),
            provenance: null);
        flow.Output(answer);
        return flow;
    }

    /// <summary>Builds the RAG flow: search sources → materialize docs → answer.</summary>
    public static Flow BuildRagFlow()
    {
        var flow = new Flow("starter-rag");
        var question = flow.Input<Question>();
        var refs = flow.AddSearchSources(question, query: artifact => artifact.Data.Text, limit: 5, name: "search");
        var docs = flow.AddMaterializeDoc<Doc>(
            refs,
            docFactory: (_, refArtifact, content) => new Doc(
                content?.ToString() ?? "",
                refArtifact.Data.Locator,
                refArtifact.Data.Title),
            name: "resolve");
        var answer = flow.Node<RagAnswer>(
            "answer",
            async ctx =>
            {
                var q = ctx.Get<Question>("question").Data.Text;
                var materialized = ctx.GetAll<Doc>("docs");
                if (materialized.Count == 0)
                {
                    return new RagAnswer(OfflineReply, []);
                }
                var sources = materialized.Select(doc => doc.Data.Locator)
                    .Where(locator => !string.IsNullOrWhiteSpace(locator))
                    .Distinct(StringComparer.Ordinal)
                    .ToArray();
                var fallback = string.Join("\n\n", materialized.Take(3).Select(doc => doc.Data.Text.Trim()));
                var provider = ctx.Resources.TryGet<ILLMProvider>();
                var text = fallback;
                if (provider is not null)
                {
                    try
                    {
                        var prompt = string.Join("\n\n", materialized.Select(doc => $"[{doc.Data.Locator}]\n{doc.Data.Text}"));
                        var response = await provider.CompleteAsync(new LLMRequest
                        {
                            SystemPrompt = RagSystem,
                            Messages = [LLMMessage.User($"Question: {q}\n\nSources:\n{prompt}")],
                        }, ctx.CancellationToken).ConfigureAwait(false);
                        if (!string.IsNullOrWhiteSpace(response.Message.Content))
                        {
                            text = response.Message.Content.Trim();
                        }
                    }
                    catch (Exception ex) when (ex is LLMProviderException or HttpRequestException or InvalidOperationException)
                    {
                        // Deterministic passage fallback.
                    }
                }
                return NodeOutput.Create(
                    new RagAnswer(text, sources),
                    links: materialized.Select(doc => new ProvenanceLink(Relations.SupportedBy, doc.Id)).ToArray());
            },
            Inputs.Of(("question", question.Readonly()), ("docs", docs.Debounce().Many())),
            provenance: null);
        flow.Output(answer);
        return flow;
    }

    /// <summary>Builds the tool-agent flow with the <c>add</c> tool.</summary>
    public static Flow BuildToolsFlow(ILLMProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        var add = LLMTools.Function(
            (double a, double b) => (a + b).ToString(CultureInfo.InvariantCulture),
            name: "add",
            description: "Add two numbers and return the sum.");
        var flow = new Flow("starter-tools");
        var question = flow.Input<Question>();
        var answer = flow.AddToolAgent(
            "assistant",
            question,
            [add],
            goal: q => q.Text,
            options: new ToolAgentOptions
            {
                Provider = provider,
                SystemPrompt = "Use the add tool whenever arithmetic is needed.",
                Hitl = true,
            });
        flow.Output(answer);
        return flow;
    }

    /// <summary>Builds the chat flow.</summary>
    public static Flow BuildChatFlow()
    {
        var flow = new Flow("starter-chat");
        var question = flow.Input<Question>();
        var reply = flow.Node<ChatReply>(
            "chat_reply",
            async ctx =>
            {
                var text = ctx.Get<Question>("question").Data.Text;
                var provider = ctx.Resources.TryGet<ILLMProvider>();
                if (provider is not null)
                {
                    try
                    {
                        var response = await provider.CompleteAsync(new LLMRequest
                        {
                            SystemPrompt = "You are a concise, friendly assistant.",
                            Messages = [LLMMessage.User(text)],
                        }, ctx.CancellationToken).ConfigureAwait(false);
                        if (!string.IsNullOrWhiteSpace(response.Message.Content))
                        {
                            return new ChatReply(response.Message.Content);
                        }
                    }
                    catch (Exception ex) when (ex is LLMProviderException or HttpRequestException or InvalidOperationException)
                    {
                        // Offline fallback below.
                    }
                }
                return new ChatReply(OfflineReply);
            },
            Inputs.Of(("question", question)),
            provenance: null);
        flow.Output(reply);
        return flow;
    }

    /// <summary>Builds the starter app host with optional URL, data dir and provider.</summary>
    public static WebApplication BuildWebApplication(
        string? url = "http://127.0.0.1:5000",
        string? dataDir = null,
        ILLMProvider? provider = null,
        bool detectEnvironment = true)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.Logging.AddReactifactLogging();
        if (url is not null)
        {
            builder.WebHost.UseUrls(url);
        }
        if (provider is null && detectEnvironment)
        {
            DotEnv.Load();
            var spec = LLMSpec.DetectEnvironment();
            provider = spec?.Build(onError: failure =>
                Console.Error.WriteLine($"LLM unavailable ({failure.Reason}); using offline fallbacks."));
        }
        var web = builder.Build();
        var root = dataDir is null ? null : Path.GetFullPath(dataDir);
        ITraceStore traceStore = root is null ? new InMemoryTraceStore() : new SqliteTraceStore(Path.Combine(root, "traces.db"));
        var knowledge = Path.Combine(AppContext.BaseDirectory, "knowledge");
        if (!Directory.Exists(knowledge))
        {
            var repoCandidate = Path.Combine(Directory.GetCurrentDirectory(), "examples", "Reactifact.StarterApp", "knowledge");
            if (Directory.Exists(repoCandidate))
            {
                knowledge = repoCandidate;
            }
        }
        var structured = BuildStructuredFlow().BuildApplication(new RunConfig
        {
            Resources = Resources(provider),
            Traces = true,
            TraceStore = traceStore,
        });
        var ragResources = Resources(provider);
        ragResources.RegisterSource(new FileSystemSource(knowledge, "docs"));
        var rag = BuildRagFlow().BuildApplication(new RunConfig
        {
            Resources = ragResources,
            Traces = true,
            TraceStore = traceStore,
        });
        var chat = BuildChatFlow().BuildApplication(new RunConfig
        {
            Resources = Resources(provider),
            Traces = true,
            TraceStore = traceStore,
        });
        var tools = provider is null
            ? null
            : BuildToolsFlow(provider).BuildApplication(new RunConfig
            {
                Resources = Resources(provider),
                Traces = true,
                TraceStore = traceStore,
            });
        ISessionStore sessions = root is null
            ? new InMemorySessionStore()
            : new FileSessionStore(Path.Combine(root, "sessions"));
        web.MapGet("/api/provider", () => Results.Json(new Dictionary<string, object?>
        {
            ["provider"] = provider?.GetType().Name,
            ["mode"] = provider is null ? "offline" : "model",
        }, JsonDefaults.Options));
        web.MapGet("/api/ready", () => Results.Json(new { ok = true, in_flight = 0 }, JsonDefaults.Options));
        web.MapPost("/api/ask", async (AskRequest request, HttpContext context) =>
        {
            var mode = string.IsNullOrWhiteSpace(request.Mode) ? "rag" : request.Mode.ToLowerInvariant();
            if (mode is not ("agent" or "rag" or "tools"))
            {
                return Results.Json(new { error = "mode must be agent, rag or tools" }, JsonDefaults.Options, statusCode: 400);
            }
            if (mode == "agent")
            {
                var run = await structured.RunAsync(new Question(request.Question), cancellationToken: context.RequestAborted).ConfigureAwait(false);
                return Results.Json(new AskResponse("agent", run.Context.Latest<AnswerBody>()?.Data.Text ?? OfflineReply, []), JsonDefaults.Options);
            }
            if (mode == "rag")
            {
                var run = await rag.RunAsync(new Question(request.Question), cancellationToken: context.RequestAborted).ConfigureAwait(false);
                var answer = run.Context.Latest<RagAnswer>()?.Data;
                if (answer is not null)
                {
                    return Results.Json(new AskResponse("rag", answer.Text, answer.Sources), JsonDefaults.Options);
                }
                var docs = run.Context.List<Doc>();
                if (docs.Count > 0)
                {
                    return Results.Json(new AskResponse(
                        "rag",
                        string.Join("\n\n", docs.Take(3).Select(doc => doc.Data.Text.Trim())),
                        docs.Select(doc => doc.Data.Locator).Where(locator => locator.Length > 0).ToArray()), JsonDefaults.Options);
                }
                return Results.Json(new AskResponse("rag", OfflineReply, []), JsonDefaults.Options);
            }
            if (tools is null)
            {
                return Results.Json(new AskResponse("tools", OfflineReply, []), JsonDefaults.Options);
            }
            var toolRun = await tools.RunAsync(new Question(request.Question), cancellationToken: context.RequestAborted).ConfigureAwait(false);
            return Results.Json(new AskResponse("tools", toolRun.Context.Latest<ToolAgentReply>()?.Data.Text ?? OfflineReply, []), JsonDefaults.Options);
        });
        if (web.Services.GetService(typeof(IAuthorizationService)) is null)
        {
            web.Logger.LogWarning(
                "StarterApp is a local demo and maps its HTTP endpoints anonymously because ASP.NET Core " +
                "authorization services are not registered. Add authentication/authorization and remove the " +
                "explicit RequireAuthorization = false opt-outs before exposing it beyond localhost.");
        }
        web.MapReactifactChat(chat, new ReactifactChatOptions
        {
            Store = sessions,
            SeedFactory = message => new Question(message),
            ReplyFactory = result => result.Context.Latest<ChatReply>()?.Data.Text ?? OfflineReply,
            RequireAuthorization = false, // explicit local-demo opt-out; see startup warning above
        });
        web.MapReactifactTracePages(traceStore, title: "Reactifact starter app traces", requireAuthorization: false);
        var index = Path.Combine(AppContext.BaseDirectory, "starter-web", "index.html");
        if (File.Exists(index))
        {
            web.MapGet("/", () => Results.Content(File.ReadAllText(index), "text/html; charset=utf-8"));
        }
        return web;
    }

    /// <summary>Runs the web host.</summary>
    public static async Task<int> RunAsync(string[] args, TextWriter output, TextWriter error)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);
        if (args.Contains("--help", StringComparer.OrdinalIgnoreCase) || args.Contains("-h", StringComparer.OrdinalIgnoreCase))
        {
            await output.WriteLineAsync("""
                Reactifact.StarterApp — copy-pasteable multi-shape app

                Usage:
                  dotnet run --project examples/Reactifact.StarterApp -- [--url http://127.0.0.1:5000] [--data <dir>]
                """).ConfigureAwait(false);
            return 0;
        }
        var url = ValueOf(args, "--url") ?? "http://127.0.0.1:5000";
        var dataDir = ValueOf(args, "--data");
        await using var web = BuildWebApplication(url, dataDir);
        await output.WriteLineAsync($"Reactifact starter app: {url}").ConfigureAwait(false);
        await output.WriteLineAsync("Endpoints: /api/ask, /api/chat, /api/provider, /api/ready, /traces").ConfigureAwait(false);
        await web.RunAsync().ConfigureAwait(false);
        return 0;
    }

    private static RuntimeResources Resources(ILLMProvider? provider)
    {
        var resources = new RuntimeResources();
        if (provider is not null)
        {
            resources.Register<ILLMProvider>(provider);
        }
        return resources;
    }

    private static string? ValueOf(string[] args, string option)
    {
        for (var index = 0; index < args.Length; index++)
        {
            if (string.Equals(args[index], option, StringComparison.Ordinal))
            {
                return index + 1 < args.Length ? args[index + 1] : null;
            }
            if (args[index].StartsWith(option + "=", StringComparison.Ordinal))
            {
                return args[index][(option.Length + 1)..];
            }
        }
        return null;
    }
}
