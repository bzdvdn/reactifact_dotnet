using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging;
using Reactifact.AI;
using Reactifact.AspNetCore;
using Reactifact.Logging;
using Reactifact.Mcp;
using Reactifact.Mcp.AspNetCore;
using Reactifact.Sqlite;

namespace Reactifact.ChatMcp;

/// <summary>
/// One app exposing a typed chat flow and an MCP server from the same process:
/// they share one trace store but write separate <c>chat</c> and <c>mcp</c>
/// scopes and mount two independent trace dashboards.
/// </summary>
public static class ChatMcpExample
{
    /// <summary>Trace scope for chat turns.</summary>
    public const string ChatScope = "chat";

    /// <summary>Trace scope for standalone MCP tool calls.</summary>
    public const string McpScope = "mcp";

    /// <summary>Builds the MCP server with standalone call tracing into the shared store.</summary>
    public static McpServer BuildMcpServer(ITraceStore traceStore, Catalog? catalog = null)
    {
        ArgumentNullException.ThrowIfNull(traceStore);
        return new McpServer(
            CatalogTools.Create(catalog),
            name: "chat-mcp-demo",
            tracing: new McpTraceConfig
            {
                TraceStore = traceStore,
                ContextFactory = _ => new McpTraceContext
                {
                    Scope = McpScope,
                    SessionId = "mcp:demo",
                    Metadata = new Dictionary<string, string> { ["surface"] = "mcp" },
                },
                RecordArguments = true,
                RecordOutput = true,
                Redactor = new RegexRedactor(),
                MaxDataChars = 2_000,
                ClassifyError = ClassifyError,
            });
    }

    /// <summary>Marks JSON <c>{"error": ...}</c> tool payloads as trace errors only.</summary>
    public static string? ClassifyError(object? result)
    {
        if (result is not string text || string.IsNullOrWhiteSpace(text))
        {
            return null;
        }
        try
        {
            using var document = JsonDocument.Parse(text);
            if (document.RootElement.ValueKind == JsonValueKind.Object &&
                document.RootElement.TryGetProperty("error", out var error) &&
                error.ValueKind == JsonValueKind.String &&
                !string.IsNullOrWhiteSpace(error.GetString()))
            {
                return error.GetString();
            }
        }
        catch (JsonException)
        {
            return null;
        }
        return null;
    }

    /// <summary>Builds the combined chat + MCP ASP.NET Core application.</summary>
    public static WebApplication BuildWebApplication(
        string? url = null,
        string? dataDir = null,
        ITraceStore? traceStore = null,
        ISessionStore? sessionStore = null)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        AddLocalAppSettings(builder);
        builder.Logging.AddReactifactLogging(builder.Configuration);
        if (url is not null)
        {
            builder.WebHost.UseUrls(url);
        }
        var web = builder.Build();
        var sharedTrace = traceStore ?? (dataDir is null
            ? new InMemoryTraceStore()
            : new SqliteTraceStore(Path.Combine(dataDir, "traces.db")));
        var sessions = sessionStore ?? (dataDir is null
            ? new InMemorySessionStore()
            : new SqliteSessionStore(Path.Combine(dataDir, "sessions.db")));
        var chatApp = ChatMcpFlow.BuildApplication(sharedTrace);
        var mcpServer = BuildMcpServer(sharedTrace);
        var chatTraces = new ScopedTraceStore(sharedTrace, ChatScope);
        var mcpTraces = new ScopedTraceStore(sharedTrace, McpScope);

        web.MapReactifactTracePages(
            chatTraces,
            prefix: "/dashboards/chat",
            title: "Chat traces",
            traceColumns: ChatMcpFlow.ChatTraceColumns(),
            dashboardId: ChatScope,
            requireAuthorization: false);
        web.MapReactifactTracePages(
            mcpTraces,
            prefix: "/dashboards/mcp",
            title: "MCP traces",
            traceColumns: McpTraceColumns.Default(),
            dashboardId: McpScope,
            requireAuthorization: false);
        web.MapReactifactChat(chatApp, new ReactifactChatOptions
        {
            Store = sessions,
            SeedFactory = message => new ChatQuestion(message),
            ReplyFactory = result => result.Context.Latest<ChatReply>()?.Data.Text ?? "No reply.",
            DataFactory = result => ChatMcpFlow.State(result),
            HistoryFactory = context => ChatMcpFlow.History(context),
            RequireAuthorization = false,
        });
        web.MapMcp(mcpServer, options =>
        {
            options.Path = "/mcp";
            options.RequireAuthorization = false;
        });
        web.MapGet("/", () => Results.Content(RenderLandingPage(), "text/html; charset=utf-8"));
        web.MapGet("/api/health", () => Results.Json(new Dictionary<string, object?> { ["ok"] = true }));
        web.MapGet("/health", () => Results.Json(new Dictionary<string, object?> { ["ok"] = true }));
        return web;
    }

    /// <summary>Runs the offline CLI demo (default) or hosts the web app (<c>web</c>).</summary>
    public static async Task<int> RunAsync(string[] args, TextWriter output, TextWriter error)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);
        if (args.Contains("--help", StringComparer.OrdinalIgnoreCase) || args.Contains("-h", StringComparer.OrdinalIgnoreCase))
        {
            await output.WriteLineAsync("""
                Reactifact.ChatMcp — chat + MCP in one process, two dashboards

                Usage:
                  dotnet run --project examples/Reactifact.ChatMcp                     # CLI demo
                  dotnet run --project examples/Reactifact.ChatMcp -- web             # web on :5084
                  dotnet run --project examples/Reactifact.ChatMcp -- web --url=http://127.0.0.1:5090 --data=.chat-mcp
                """).ConfigureAwait(false);
            return 0;
        }
        if (args.Contains("web", StringComparer.OrdinalIgnoreCase) || args.Contains("--web", StringComparer.OrdinalIgnoreCase))
        {
            var url = args.FirstOrDefault(argument => argument.StartsWith("--url=", StringComparison.Ordinal))?[6..]
                      ?? "http://127.0.0.1:5084";
            var dataDir = args.FirstOrDefault(argument => argument.StartsWith("--data=", StringComparison.Ordinal))?[7..];
            await using var web = BuildWebApplication(url, dataDir);
            await output.WriteLineAsync($"Reactifact chat+mcp: {url}").ConfigureAwait(false);
            await output.WriteLineAsync(
                "Chat: /api/chat, /api/chat/stream  MCP: /mcp  Dashboards: /dashboards/chat/traces, /dashboards/mcp/traces")
                .ConfigureAwait(false);
            await web.RunAsync().ConfigureAwait(false);
            return 0;
        }
        var traceStore = new InMemoryTraceStore();
        var chat = ChatMcpFlow.BuildChat(new InMemorySessionStore(), traceStore);
        var chatTurn = await chat.InvokeAsync("tea", "demo").ConfigureAwait(false);
        var server = BuildMcpServer(traceStore);
        await server.HandleJsonAsync("""
            {"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-03-26","clientInfo":{"name":"chat-mcp-cli","version":"0.1"}}}
            """).ConfigureAwait(false);
        var search = await server.HandleJsonAsync(
            """{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"search_catalog","arguments":{"query":"tea"}}}"""
        ).ConfigureAwait(false);
        var missing = await server.HandleJsonAsync(
            """{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"get_catalog_item","arguments":{"item_id":"missing"}}}"""
        ).ConfigureAwait(false);
        await output.WriteLineAsync("chat+mcp — one store, two scopes, two dashboards").ConfigureAwait(false);
        await output.WriteLineAsync($"chat reply:       {chatTurn.Reply}").ConfigureAwait(false);
        await output.WriteLineAsync($"mcp search:       {McpText(search)}").ConfigureAwait(false);
        await output.WriteLineAsync($"mcp unknown item: {McpText(missing)}").ConfigureAwait(false);
        var shared = traceStore.List().Count;
        await output.WriteLineAsync(
            $"traces: total={shared}, chat={new ScopedTraceStore(traceStore, ChatScope).List().Count}, mcp={new ScopedTraceStore(traceStore, McpScope).List().Count}")
            .ConfigureAwait(false);
        return 0;
    }

    private static string McpText(string? response)
    {
        if (string.IsNullOrWhiteSpace(response))
        {
            return "(no response)";
        }
        try
        {
            using var document = JsonDocument.Parse(response);
            return document.RootElement.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString()
                   ?? response;
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return response;
        }
    }

    private static string RenderLandingPage() => """
        <!doctype html><html lang="en"><head><meta charset="utf-8">
        <meta name="viewport" content="width=device-width, initial-scale=1"><title>Chat + MCP — reactifact</title>
        <style>body{margin:0;background:#10151a;color:#e6edf3;font:15px/1.55 system-ui,sans-serif}
        main{max-width:720px;margin:0 auto;padding:48px 20px}h1{margin:0 0 14px}
        li{margin:8px 0}a{color:#ff9d5c}code{color:#8b98a5}</style></head><body><main>
        <h1>Chat + MCP — reactifact</h1>
        <ul>
          <li><a href="/dashboards/chat/traces">chat trace dashboard</a></li>
          <li><a href="/dashboards/mcp/traces">MCP trace dashboard</a></li>
          <li><code>POST /api/chat</code></li>
          <li><code>POST /api/chat/stream</code></li>
          <li><code>POST /mcp</code></li>
        </ul>
        </main></body></html>
        """;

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
}
