---
name: reactifact-observability
description: Observe, persist and debug Reactifact .NET runs — RunTrace, ITraceStore (InMemory/SQLite/PostgreSQL), ActivitySource and Meter instrumentation, structured logging with LogContext, trace dashboard pages and contracts, session/checkpoint/replay/branch workflows, and Reactifact.Hosting DI. Use when asked to trace, log, monitor, persist/resume sessions, replay/branch contexts, inspect traces/contracts or wire a Reactifact app into a host. Not for writing unit tests (reactifact-testing) or datasets/eval (reactifact-eval).
---

# Observability, persistence and replay (.NET)

## Traces

Enable tracing with `RunConfig { Traces = true, TraceStore = store }` or
`application.WithTraces()` / `WithTraceStore(store)`. Stores: `InMemoryTraceStore`,
`SqliteTraceStore(path, maxTraces?)`, `PostgresTraceStore(dsn)` (tags/annotations
in Postgres), plus `ITraceQueryStore`/`ITraceReviewStore` capabilities. Async
hosts should prefer `IAsyncTraceStore` (`SaveAsync`/`LatestAsync`/`GetAsync`/
`ListAsync`/`ClearAsync`), `IAsyncTraceQueryStore.QueryAsync` and
`IAsyncTraceReviewStore`; sync members are convenience wrappers.

```csharp
var store = new SqliteTraceStore(".knowledge/traces.db", maxTraces: 2000);
var app = flow.BuildApplication(new RunConfig
{
    Traces = true,
    TraceStore = store,
    Resources = resources,
});
var result = await app.RunAsync(new Question("hello"));
RunTrace? trace = result.Trace; // Id, Flow, Outcome, DurationMs, Hash, Spans, LlmCalls, ToolCalls, Decisions...
```

`RunTrace` records generations and `NodeSpan`s (trigger, reads, writes/write refs,
relations, contract, committed/succeeded/isolated, error, duration), LLM/tool
calls (model/provider/tokens/messages/arguments/output/reasoning), session/
branch/parent/scope metadata, HITL pending/resumed ids, decisions and metadata.
`RunConfig.Resources.Redactor` (`RegexRedactor`, `NoopRedactor`, `IRedactor`)
redacts trace text before persistence without changing live context.
Captured text previews are bounded (~4000 chars); trace-store save failures are
logged and never fail a run; saves have a bounded timeout.

## OpenTelemetry: activities and metrics

`ReactifactTelemetry` (namespace `Reactifact`) publishes:
- `ActivitySource` name `Reactifact`: `reactifact.run` → `reactifact.generation`
  → `reactifact.node`/`reactifact.llm`/`reactifact.tool` activities with tags
  (`reactifact.flow`, `reactifact.outcome`, `reactifact.hash`, `reactifact.node`, ...);
- `Meter` name `Reactifact`: `reactifact.runs`, `reactifact.run.duration`,
  `reactifact.node.duration`, `reactifact.errors`, `reactifact.llm.calls`,
  `reactifact.llm.duration`, `reactifact.llm.tokens`, `reactifact.tool.calls`,
  `reactifact.tool.duration` with `reactifact.*` tags.

Wire OpenTelemetry with a listener for `Reactifact` ActivitySource/Meter.
Telemetry is best-effort: sinks/progress callbacks never change run state or
context hash.

## Logging

Core logs through `Microsoft.Extensions.Logging.Abstractions` and is silent by
default. `Reactifact.Logging` adds human/JSON console + rolling file sinks:

```csharp
using Reactifact.Logging;
using var logging = ReactifactLogging.Configure(options =>
{
    options.Format = "json";
    options.Level = Microsoft.Extensions.Logging.LogLevel.Debug;
    options.File = new LogFileOptions { Path = "logs/reactifact.log", Rolling = "day", RetainDays = 7 };
});
// ASP.NET Core: builder.Logging.AddReactifactLogging(builder.Configuration);
```

`LogContext` (AsyncLocal) carries `run_id`, `session_id`, `generation`, `agent`,
`request_id` and custom fields (`LogContext.Bind("tenant", "acme")`). Logs carry
metadata/counters, never prompts or artifact payloads. `RuntimeResources.LoggerFactory`
takes precedence over the global factory.

## Dashboard, sessions and contracts

`Reactifact.AspNetCore.Dashboard` maps HTML pages and JSON APIs with
`MapReactifactDashboard(application, options)` (or `MapReactifactTracePages` /
`MapReactifactContractsPage`): `/traces`, `/sessions`, `/hitl`, `/contracts`,
`/api/ui/*` with filters, tags/annotations, export, compare, diagram, trace
columns, session timeline and artifact history. `MapReactifact` in
`Reactifact.AspNetCore` is API-only (`/run`, `/stream`). Configure
`TraceColumns` (e.g., `TraceColumns.Chat()`) to project fields into list views;
`DashboardId` namespaces local UI preferences.

## Persistence, replay and branching

- Session stores: `InMemorySessionStore`, `FileSessionStore`,
  `SqliteSessionStore`, `PostgresSessionStore` (`ISessionStore`,
  `IAsyncConcurrentSessionStore`, `ISessionOwnerStore`, `ISessionLockProvider`);
  `SessionStoreExtensions` add `Checkpoints`, `LoadAt` and `Fork`.
- `ContextSerializer.ToJson/FromJson/ToSnapshot/FromSnapshot` validate types
  (register custom artifact types via `ArtifactTypes.Register<T>()`) and content
  hashes; `SaveFile` writes atomically. `Context.At(version)` / `Checkpoints()`
  reconstruct historical state; `Clone()/Branch()/Merge(..., resolvers)` explore
  parallel branches deterministically.
- `Replay.VerifyAsync(application, seed)` checks determinism; `TraceScenario`
  converts a `RunTrace` into a regression scenario. `ScenarioLab` and `EvalRunner`
  cover testing/quality.
- CLI: `reactifact traces --db <path> [--latest|--id ...]`,
  `reactifact scenario --db <path> [--run-id ...] --output <path>`,
  `reactifact contracts ...`.

## Hosting

`Reactifact.Hosting` (`services.AddReactifact(...)`) registers singleton
`Application`/`RuntimeResources`, uses host DI as fallback for `[FromService]`,
supports `FlowFactory`, `TraceStore`, `RunConfig` and `ConfigureResources`. The
`Reactifact.Templates` web template combines it with chat + dashboard; see
`reactifact-web`.
