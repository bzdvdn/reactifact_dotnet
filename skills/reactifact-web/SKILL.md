---
name: reactifact-web
description: Serve Reactifact for .NET apps over ASP.NET Core — Reactifact.Hosting AddReactifact, MapReactifact /MapReactifactChat /MapReactifactDashboard, canonical chat + SSE endpoints, online-eval endpoints, per-user/session ownership, request limits, authorization defaults, trace redaction and static Web/templates UI. Use when adding HTTP/SSE/chat/dashboard endpoints to a C#/.NET agent, wiring DI/options in WebApplicationBuilder, or fixing web security/ownership/streaming behavior. Not for core Flow authoring (reactifact-agents) or knowledge web endpoints alone (reactifact-knowledge).
---

# Web and ASP.NET Core with Reactifact .NET

Packages: `Reactifact.AspNetCore` (minimal API: `/run`, `/stream`, chat,
online-eval, security conventions), optional
`Reactifact.AspNetCore.Dashboard` (`MapReactifactDashboard`, trace/session/HITL/
contracts pages), `Reactifact.Hosting` (`AddReactifact` DI/options integration).
The API package is API-only; only hosts that reference the Dashboard package
ship HTML pages.

## Minimal app with Hosting + chat + dashboard

```csharp
using Microsoft.Extensions.DependencyInjection;
using Reactifact;
using Reactifact.AspNetCore;
using Reactifact.Hosting;

var builder = WebApplication.CreateBuilder(args);

var flow = new Flow("agent");
var question = flow.Input<Question>();
var answer = flow.Node<Answer>("answer", Steps.Reply, Inputs.Of(("question", question)));
flow.Output(answer);

builder.Services.AddReactifact(options =>
{
    options.Flow = flow;
    options.RunConfig = new RunConfig
    {
        Traces = true,
        Budget = new Budget { MaxRuns = 20 },
    };
    // optional:
    // options.TraceStore = new InMemoryTraceStore();
    // options.FlowFactory = sp => BuildFlow(sp);
    // options.ConfigureResources = (resources, sp) => resources.Register<IMyService>(...);
});

var app = builder.Build();
var reactifact = app.Services.GetRequiredService<Application>();

app.MapReactifactChat(reactifact, new ReactifactChatOptions
{
    SeedFactory = message => new Question(message),
    ReplyFactory = result => result.Context.Latest<Answer>()?.Data.Text ?? "No answer.",
    // PendingAnswerFactory = (message, typeId) => ..., DataFactory = ..., HistoryFactory = ...
});
app.MapReactifactDashboard(reactifact, options =>
{
    options.PathPrefix = "";
    options.TraceColumns = TraceColumns.Chat();
});
app.MapGet("/health", () => Results.Json(new { ok = true }));
app.Run();
```

Use `builder.Services.AddSingleton<IMyService>(...)` for dependencies; steps
inject them with `[FromService]`. Avoid calling `AddReactifact` twice; use
`FlowFactory` when the flow needs services from DI.

## Endpoints

- `MapReactifact` (API only): `POST /run` (JSON seed → result + optional trace),
  `POST /stream` (SSE progress then result/error).
- `MapReactifactChat`: canonical `POST /api/chat`, `POST /api/chat/stream` (SSE
  `session`/`status`/`tool`/`message`/`error`), legacy `POST /chat`,
  `POST /chat/stream`, `GET /chat/history/{id}`, `GET/DELETE /api/runs/{id}`,
  `GET/DELETE /runs/{id}`. `PathPrefix` shifts the group (e.g. `/ops`).
- `MapReactifactDashboard`: pages `/traces`, `/sessions`, `/hitl`, `/contracts`
  and `/api/ui/*`; toggles `MapTracePages`/`MapContractsPage`; `DashboardId`
  namespaces browser preferences; `TraceColumns` controls trace list columns.
- `MapOnlineEval(evaluator)`: `POST /api/evals/run`, `GET /api/evals/report`,
  `GET /api/evals/summary`.
- Knowledge package adds `MapKnowledge(docStore, index, ledger, prefix: "/knowledge", mapRootApi: true)`.

## Security defaults

`ReactifactApiOptions` / `ReactifactChatOptions` / `ReactifactDashboardOptions`:
- `RequireAuthorization`: when null (default), endpoints automatically require
  authorization if ASP.NET Core `AddAuthentication/AddAuthorization` services are
  registered; otherwise a warning is logged. Set `false` only for explicit local
  demos, or `true` to fail if auth services are missing.
- `ExposeErrorDetails` defaults false (no exception messages to clients).
- `MaxRequestBodyBytes` defaults 1 MiB (413 over limit); `MaxInMemoryTraces`
  default 1000; `RedactTraces` applies `RegexRedactor` to trace text when no
  resource redactor exists.
- `OwnerResolver`/`OwnerStore` scope sessions/traces to the authenticated
  principal (default claims name identifier/subject/name); owned sessions
  reject other users. `AllowUnownedTraces` controls dashboard visibility.
- `MapA2A` is secure by default (authorization/body limits/task bounds).
- Static UI assets live in `Web/templates/index.html` of examples (copied to
  `*-web/index.html` output); `TemplateDirectory` overrides dashboard templates.

## Streaming and transports

Progress events (`ctx.Progress`/`Progress.Report`) are ephemeral and published
to SSE `event: status`/`tool`; terminal frames are awaited. `Chat` serializes
turns per session (in-process + optional `ISessionLockProvider` for multi-node
stores; SQLite/File implement file locks). For multiple workspaces/apps in one
process, mount separate `MapReactifactDashboard`/`MapReactifactChat` groups with
distinct `PathPrefix`/`DashboardId` and share or scope trace stores (see
`Reactifact.Workspaces` example).

## Client side and testing

`HttpClient`/SSE consumption is standard: `POST /api/chat/stream` returns
`text/event-stream` with `data: <json>` lines; use `HttpCompletionOption.ResponseHeadersRead`
and parse event lines. Test web hosts in-process with
`WebApplicationFactory`/`TestServer` or by calling `BuildWebApplication(url:
"http://127.0.0.1:0", detectEnvironment: false)` and sending requests to the
bound address; inject `FakeLLMProvider` and `InMemorySessionStore` so tests stay
offline and deterministic.
