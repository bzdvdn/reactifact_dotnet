# Веб и ASP.NET Core

`Reactifact.AspNetCore` превращает `Application` в HTTP-эндпоинты и SSE-поток
чата. Python-паритетный дашборд трасс/контрактов вынесен в отдельный опциональный
пакет `Reactifact.AspNetCore.Dashboard`, поэтому API-only хосты остаются лёгкими.

## Minimal API

Подключите `Reactifact.AspNetCore.Dashboard` и используйте
`MapReactifactDashboard`, чтобы смонтировать API и страницы вместе:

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

`MapReactifact` (API-only пакет) публикует:

- `POST /run` — принять JSON-вход, выполнить запуск, вернуть артефакты,
  outcome и hash.
- `POST /stream` — SSE-поток прогресса/результата.

`MapReactifactDashboard` дополнительно публикует:

- `GET /contracts` (HTML), `/api/contracts`, `/contracts/describe`,
  `/contracts/mermaid`, `/contracts.md`.
- `/traces`, `/traces/{id}`, `/sessions`, `/sessions/{id}`, `/hitl` и `/api/ui/*`
  (фильтры, теги, сравнение, экспорт, диаграмма, колонки).
- `/traces/assets/app.css`, `/traces/assets/favicon.svg`; `/ui` редиректит на
  `/traces`.

Страницы можно смонтировать явно через `MapReactifactTracePages` и
`MapReactifactContractsPage` (обе принимают `prefix`, `title`,
`templateDirectory` и опциональные `traceColumns`).

`ReactifactApiOptions`: `SeedType` (если у flow несколько входных типов),
`PathPrefix`, `TraceStore`, `CollectTraces`, `IncludeTrace`,
`RequireAuthorization`, `RedactTraces`, `OwnerResolver`.
`ReactifactDashboardOptions` наследует его и добавляет `DashboardId`,
`TemplateDirectory`, `TraceColumns`, `AllowUnownedTraces`, `Title`,
`ContractsTitle`, `MapContractsPage`, `MapTracePages`. `PathPrefix` позволяет
одному хосту монтировать несколько независимых приложений (например `/research`
и `/ops`); `Reactifact.Workspaces` использует это вместе с view `ScopedTraceStore`,
изолируя дашборды и контракты каждого workspace.

## Chat engine и канонические эндпоинты

`MapReactifactChat` (или свои `MapPost` поверх `Chat`) даёт:

- `POST /api/chat/stream` — канонический SSE: `session` → `status`/`tool`… →
  `message`; ошибки отправляются как `error`.
- `POST /api/chat` — один ход JSON (`session_id`, `reply`, `waiting`,
  `pendingQuestion`, `hash`, `outcome`, `data`).
- `GET /api/runs/{sessionId}`, `DELETE /api/runs/{sessionId}` и алиасы
  `/runs/{sessionId}`.
- Legacy-алиасы `/chat`, `/chat/stream`, `/chat/history/{sessionId}`.

`Chat` не зависит от транспорта (см. [Агенты и AI](agents-and-ai.md)). Хост
собирает `Chat` через `ChatConfig`:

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

SSE-эндпоинты выставляют `text/event-stream`, `Cache-Control: no-cache` и
сбрасывают каждое событие. Ходы одной сессии сериализуются `SemaphoreSlim`;
при сбое используется настроенный fallback-ответ.

## MCP поверх HTTP

`Reactifact.Mcp.AspNetCore` предоставляет `MapMcp(server, options)` для
`Reactifact.Mcp.McpServer`. Он монтирует один stateless JSON-RPC POST-эндпоинт
(по умолчанию `/mcp`): initialize/list/call, `202` для notifications, лимит
`MaxRequestBodyBytes`, transport/request-метаданные для `McpTraceConfig` и
secure-by-default конвенцию авторизации (для локального демо явно
`RequireAuthorization = false`):

```csharp
web.MapMcp(mcpServer, options =>
{
    options.Path = "/mcp";
    options.RequireAuthorization = false; // локальное демо; для public включите auth
});
```

`Reactifact.ChatMcp` объединяет чат и MCP в одном хосте с двумя раздельными
дашбордами (`dashboardId: "chat"` и `dashboardId: "mcp"`) поверх общего
`ITraceStore`; MCP-дашборд использует `McpTraceColumns.Default()`.

## Online evaluation эндпоинты

```csharp
var evaluator = new OnlineEvaluator(traceStore, config);
app.MapOnlineEval(evaluator); // POST /api/evals/run, GET /api/evals/report, /summary
```

`/report` и `/summary` возвращают 404 до первого батча.

## Хостинг и конфигурация

Веб-примеры читают `Reactifact:Logging` и `Reactifact:AI` из
`appsettings.json` (поиск вверх от content root), очищают стандартные
провайдеры и вызывают `AddReactifactLogging(builder.Configuration)`. Статика UI
копируется в `devops-web`, `support-web`, `knowledge-web` рядом с бинарником и
раздаётся через `PhysicalFileProvider`/`UseStaticFiles`.

`ResourceContext` (`SessionId`, `Request` с `scope`, `branch`, `parent_run_id`,
`trace_metadata`) заполняется адаптерами/чатом для обогащения логов и трасс.
Трассы хранятся в памяти, SQLite или PostgreSQL; trace UI использует
`ITraceReviewStore` хранилища для durable-тегов.

## Существующие хосты примеров

- `DevOpsServer` — кэш `Application`/`Chat` по пользователю, заголовок
  `X-User`, guardrails/authz, колонки `Question`/`Pending`/`User reply`/
  `Answer`, `/api/evals/*`.
- `SupportServer` — refund-flow, chat-адаптер, `TraceColumns.Chat()`,
  `/health`.
- `KnowledgeServer` — SSE-чат, колонки `Question`/`Answer`/`Sources`,
  `/knowledge/`, `/api/knowledge/status` и эндпоинты журнала задач (и под
  `/knowledge/api/knowledge/*`), `/api/runs/*`, `/contracts`.
- `ChatMcp` — чат + MCP в одном процессе, общий trace store, раздельные
  дашборды `chat`/`mcp` и HTTP-эндпоинт `MapMcp`.
- `MedicLabServer`, `RepairServer`, `ForkLabServer`, `KnowledgeFormatsWeb` —
  интерактивные HITL chat/web примеры с трассами (и CSV/serve эндпоинтами).

## Примечания

- Аутентификация/авторизация HTTP-запросов — ответственность хоста; DevOps-
  пример показывает header-пользователя с `PermissionPolicy` внутри runtime.
- Тип seed выводится, если у flow один входной тип; иначе задайте `SeedType`.
- SSE — однонаправленный поток; reconnect/resume — на уровне хоста.
