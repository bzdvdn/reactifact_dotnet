# Reactifact.ChatMcp

One ASP.NET Core process exposing **both** a typed chat flow and an MCP server,
sharing one trace store but writing two independent trace scopes:

| Surface | Entry point | Trace scope | Dashboard |
| --- | --- | --- | --- |
| Chat | `POST /api/chat`, `POST /api/chat/stream` | `chat` | `/dashboards/chat/traces` |
| MCP | `POST /mcp` (JSON-RPC over HTTP) | `mcp` | `/dashboards/mcp/traces` |

The chat dashboard has `Question` / `Reply` columns derived from the chat
artifacts; the MCP dashboard uses `McpTraceColumns.Default()` (`MCP tool` from
`McpToolCall`). `DashboardId` keeps browser column visibility and saved views
separate even though both dashboards share the same origin and trace store.

No LLM or API key is needed: both sides search the same tiny in-memory catalog.
MCP tools return `{"error": ...}` for an unknown item; `McpTraceConfig`
classifies that payload as a trace error without changing the MCP response.

## Run

```bash
# deterministic CLI demo
dotnet run --project examples/Reactifact.ChatMcp

# web host on http://127.0.0.1:5084
dotnet run --project examples/Reactifact.ChatMcp -- web
# optional persistence (SQLite traces + sessions):
dotnet run --project examples/Reactifact.ChatMcp -- web --data=.chat-mcp
```

Send a chat turn:

```bash
curl -s http://127.0.0.1:5084/api/chat \
  -H 'Content-Type: application/json' \
  -d '{"message":"tea","session_id":"demo"}'
```

Call the MCP endpoint with the framework client:

```csharp
using Reactifact.Mcp;

await using var client = await McpClient.ConnectHttpAsync(new Uri("http://127.0.0.1:5084/mcp"));
var tools = await client.ToolsAsync();
var result = await client.CallToolAsync("search_catalog", """{"query":"tea"}""");
Console.WriteLine(result.Text);
```

After both calls, the chat run appears only in the chat dashboard and the MCP
calls only in the MCP dashboard, while the shared trace store holds both.

## How it is wired

- **One shared store.** `BuildWebApplication` creates one `ITraceStore`
  (`InMemoryTraceStore` or `SqliteTraceStore` with `--data`), then wraps it in
  `ScopedTraceStore("chat")` and `ScopedTraceStore("mcp")` for the dashboards.
- **Chat scope.** `ChatMcpFlow.BuildApplication` sets `ResourceContext.Request["scope"] = "chat"`
  and records traces through `RunConfig.TraceStore`; the dashboard is mounted
  with `MapReactifactTracePages(..., prefix: "/dashboards/chat", dashboardId: "chat")`.
- **MCP scope.** `BuildMcpServer` configures `McpTraceConfig` with a fixed
  `McpTraceContext(scope: "mcp", sessionId: "mcp:demo")`; `MapMcp` serves JSON-RPC
  POST at `/mcp` with transport metadata (`mcp_transport=http`, request id,
  client info) and mounts the second dashboard at `/dashboards/mcp`.
- **MCP HTTP hosting.** `Reactifact.Mcp.AspNetCore.MapMcp` is the reusable
  JSON-RPC-over-HTTP minimal API mapping around `McpServer`; notifications
  return `202 Accepted`, request/response calls return application/json, and the
  host can require ASP.NET Core authorization (this local demo opts out).

## Layout

| File | Role |
| --- | --- |
| `Models.cs` | `ChatQuestion`, `ChatReply`, `ChatTurnRequest`. |
| `Catalog.cs` | Shared in-memory catalog + `search_catalog` / `get_catalog_item` MCP tools. |
| `Steps.cs` | `[Node]` deterministic chat reply step. |
| `ChatMcpFlow.cs` | Typed flow, trace scope, chat columns and state/history projections. |
| `ChatMcpExample.cs` | Shared-store MCP server, web host assembly, landing page and CLI demo. |
| `ScopedTraceStore.cs` | Scope-filtered view over the shared trace store. |
| `Program.cs` | Entry point. |

## Tests

`tests/Reactifact.Tests/ChatMcpExampleTests.cs` starts the app, chats over
`/api/chat` and `/api/chat/stream`, calls tools over `/mcp` with `McpClient`,
and checks that the two dashboards report only their own scope while the shared
store contains both. `McpAspNetCoreTests` covers `MapMcp` directly.
