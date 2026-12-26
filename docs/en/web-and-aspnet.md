# Web and ASP.NET Core

`Reactifact.AspNetCore` turns an `Application` into HTTP endpoints and an SSE
chat stream. The Python-parity trace/contracts dashboard is an optional package,
`Reactifact.AspNetCore.Dashboard`, so API-only hosts stay lean.

## Minimal API mapping

Reference `Reactifact.AspNetCore.Dashboard` and use `MapReactifactDashboard` to
map the API and pages together:

```csharp
var builder = WebApplication.CreateBuilder(args);
builder.Services.AddSingleton<ITraceStore, InMemoryTraceStore>();
var app = builder.Build();
var trace = app.Services.GetRequiredService<ITraceStore>();

app.MapReactifactDashboard(flow.BuildApplication(new RunConfig
{
    Traces = true,
    TraceStore = trace,
}), options =>
{
    options.TraceStore = trace;
    options.IncludeTrace = true;
    options.TraceColumns = TraceColumns.Chat();
});

app.Run();
```

`MapReactifact` (API-only package) maps:

- `POST /run` — seed a JSON input, run once, return artifacts/outcome/hash.
- `POST /stream` — SSE stream of run progress/result events.

`MapReactifactDashboard` additionally maps:

- `GET /contracts` (HTML template), `/api/contracts`, `/contracts/describe`,
  `/contracts/mermaid`, `/contracts.md`.
- `/traces`, `/traces/{id}`, `/sessions`, `/sessions/{id}`, `/hitl` HTML views
  and `/api/ui/*` JSON endpoints (filters, tags, compare, export, diagram,
  columns).
- `/traces/assets/app.css`, `/traces/assets/favicon.svg`; `/ui` redirects to
  `/traces`.

The pages can also be mapped explicitly in the dashboard package:
`MapReactifactTracePages` and `MapReactifactContractsPage` each accept a
`prefix`, `title`, `templateDirectory` and an optional `traceColumns` list.

`ReactifactApiOptions` includes `SeedType` (used when the flow has multiple
input types), `PathPrefix`, `TraceStore`, `CollectTraces`, `IncludeTrace`,
`RequireAuthorization`, `RedactTraces` and `OwnerResolver`.
`ReactifactDashboardOptions` inherits it and adds `DashboardId`,
`TemplateDirectory`, `TraceColumns`, `AllowUnownedTraces`, `Title`,
`ContractsTitle`, `MapContractsPage` and `MapTracePages`. `PathPrefix` lets one
host mount several independent applications (for example `/research` and
`/ops`); `Reactifact.Workspaces` combines this with `ScopedTraceStore` views to
isolate each workspace's dashboards and contracts.

## Chat engine and canonical endpoints

`MapReactifactChat` (or custom `MapPost` handlers over `Chat`) provides:

- `POST /api/chat/stream` — canonical SSE with events `session` →
  `status`/`tool`… → `message` → done; errors are sent as `error`.
- `POST /api/chat` — one turn as JSON (`session_id`, `reply`, `waiting`,
  `pendingQuestion`, `hash`, `outcome`, `data`).
- `GET /api/runs/{sessionId}`, `DELETE /api/runs/{sessionId}` plus
  `/runs/{sessionId}` aliases.
- Legacy `/chat`, `/chat/stream`, `/chat/history/{sessionId}` aliases.

`Chat` is transport-neutral; see [Agents and AI](agents-and-ai.md). A host can
build `Chat` with `ChatConfig`:

```csharp
var chat = new Chat(app, new ChatConfig
{
    Store = new FileSessionStore("sessions"),
    SeedFactory = (message, sessionId) => new UserQuery(message, sessionId),
    PendingAnswerFactory = (message, typeId) => ...,
    ReplyFactory = result => ...,
    DataFactory = result => ...,
    HistoryFactory = sessionId => ...,
    Memory = new ChatMemory { MessageTypes = [typeof(UserQuery), typeof(ChatReply)], Keep = 500 },
});
```

SSE endpoints set `text/event-stream`, `Cache-Control: no-cache` and flush each
event. Each session turn is serialized with a `SemaphoreSlim`; failures fall
back to the configured reply.

## MCP over HTTP

`Reactifact.Mcp.AspNetCore` provides `MapMcp(server, options)` for a
`Reactifact.Mcp.McpServer`. It maps one stateless JSON-RPC POST endpoint
(default `/mcp`) that accepts initialize/list/call requests, returns `202` for
notifications, enforces `MaxRequestBodyBytes`, attaches transport/request
metadata for `McpTraceConfig`, and follows the same secure-by-default
authorization convention (opt out explicitly with `RequireAuthorization = false`
for local demos):

```csharp
web.MapMcp(mcpServer, options =>
{
    options.Path = "/mcp";
    options.RequireAuthorization = false; // local demo; enable auth for public hosts
});
```

`Reactifact.ChatMcp` combines chat and MCP in one host with two scoped
dashboards: `MapReactifactTracePages(..., prefix: "/dashboards/chat", dashboardId: "chat")`
and `MapReactifactTracePages(..., prefix: "/dashboards/mcp", dashboardId: "mcp",
traceColumns: McpTraceColumns.Default())` over a shared `ITraceStore`.

## Online evaluation endpoints

```csharp
var evaluator = new OnlineEvaluator(traceStore, config);
app.MapOnlineEval(evaluator); // POST /api/evals/run, GET /api/evals/report, /summary
```

Returns 404 for `/report` and `/summary` until the first batch runs.

## Hosting and configuration

The example hosts read `Reactifact:Logging` and `Reactifact:AI` configuration
from `appsettings.json` (helper pattern searches upward from the content root),
clear default providers and call `AddReactifactLogging(builder.Configuration)`.
Static UI assets are copied to `devops-web`, `support-web`, `knowledge-web` in
the output directory and served with `PhysicalFileProvider`/`UseStaticFiles`.

`ResourceContext` (`SessionId`, `Request` with `scope`, `branch`,
`parent_run_id`, `trace_metadata`) is populated by adapters/chat to enrich run
logs and traces. Traces can be stored in memory, SQLite or PostgreSQL; trace UI
uses the store’s `ITraceReviewStore` implementation for durable tags.

## Existing example hosts

- `DevOpsServer` — per-user `Application`/`Chat` cache, `X-User` header,
  guardrails/authz resources, trace columns
  `Question`/`Pending`/`User reply`/`Answer`, `/api/evals/*`.
- `SupportServer` — refund flow, chat adapter, trace columns via
  `TraceColumns.Chat()`, `/health`.
- `KnowledgeServer` — SSE chat, `Question`/`Answer`/`Sources` trace columns,
  `/knowledge/` page, `/api/knowledge/status` and job ledger endpoints (also
  under `/knowledge/api/knowledge/*`), `/api/runs/*`, `/contracts`.
- `ChatMcp` — chat + MCP server in one process, shared trace store, separate
  `chat`/`mcp` dashboards and `MapMcp` HTTP endpoint.
- `MedicLabServer`, `RepairServer`, `ForkLabServer`, `KnowledgeFormatsWeb` —
  interactive HITL chat/web examples with traces (and CSV/serve endpoints).

## Notes

- Authentication/authorization of HTTP requests is the host’s responsibility;
  the DevOps example demonstrates a header-based user with
  `PermissionPolicy` inside the runtime.
- Seed type is inferred when the flow has one input type; otherwise set
  `SeedType`.
- SSE endpoints are one-way streams; reconnect/resume semantics are host-level.
