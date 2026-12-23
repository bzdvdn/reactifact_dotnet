# Reactifact для .NET

Типизированные реактивные графы агентов: `Context` с версионируемыми
артефактами, `Flow` из типизированных портов, реактивная диспетчеризация,
атомарные патчи, provenance и воспроизводимые хеши. Это порт ядра
[Python-фреймворка Reactifact](../CTXSPACE) на C# / .NET 10.

> **Статус:** `v0.45` — ядро с усиленными инвариантами, статическими
> контрактами, трассами, персистентностью контекста, сессиями,
> replay-верификацией, наблюдаемостью, композицией графа, агентными
> возможностями, `RuntimeResources`, типизированными `RelationName`/
> `QuestionKind`/статусами и `Scope`, `[Tool]`-атрибутом, `ToolCatalog` и
> approval-политикой, per-run `ResourcesFactory`, tool-call и LLM-спанами,
> trace/contracts UI, session-чатом, собственным AI-слоем
> (`ILLMProvider`/`LLMTool`/`ToolLoop`/`AddToolAgent` с HITL-паузой через
> `PendingQuestion` и resume в чате), `ScenarioLab`, eval, CLI, примерами
> `Reactifact.DevOps` (CLI + web-чат + LLM-агент с tools/HITL) и
> `Reactifact.Support` (CLI + web-чат), `LLMSpec`/`EmbeddingSpec`/`.env`/
> appsettings-конфигурацией, Python-паритетными HTML-страницами трейсов
> (`/traces`, `/sessions`, `/hitl`), контрактов, расширенным трейсингом,
> typed-событиями `ToolLoop`, `ToolPolicy`, `ObservationStore`, native
> reasoning/structured output, trace-to-test `TraceScenario`,
> deferred `ToolCatalog`, MCP-клиентом (`Reactifact.Mcp`), prompt masking
> (`Reactifact.Masking`), trace columns, trace redaction hook,
> PostgreSQL checkpoint/session/trace stores (`Reactifact.Postgres`) с
> append-log compaction сессий, durable trace tags, MCP-сервер, masking
> SQLite-словарь, CLI `scenario --from-trace`, guardrails/authz/MemoryStore,
> clarify-HITL в `AddToolAgent`, structured logging (`Reactifact.Logging`),
> ядро Knowledge-пайплайна и SQLite-бэкенды (`Reactifact.Knowledge`,
> `Reactifact.Knowledge.Sqlite`), `Source`/`SourceRef`/`CsvSource`/`FileSystemSource`,
> `IndexSource`-bridge, retrieval-метрики/`evaluate_pipeline`, рецепты skills,
> примеры `Reactifact.Knowledge` и `Reactifact.KnowledgeBase`, инъектируемый
> `Changes` для нескольких артефактов; старый `/ui`-дашборд удалён,
> `/ui` редиректит на Python-паритетный `/traces`.
> Демо из Python-версии воспроизведено полностью.
> См. [Дорожную карту](#дорожная-карта).

## Быстрый старт

```csharp
using Reactifact;

record Question(string Text);
record Answer(string Text);

async Task Main()
{
    var flow = new Flow("qa");
    var question = flow.Input<Question>();
    var answer = flow.Node<Answer>(
        "answer",
        ctx => new Answer(ctx.Value<Question>(question).Text.ToUpperInvariant()),
        Inputs.Of(("question", question)));
    flow.Output(answer);

    // Compile() возвращает неизменяемый CompiledFlow, BuildApplication() — исполняемое приложение.
    var app = flow.BuildApplication();
    var result = await app.RunAsync(new Question("why did spend jump in q2?"));

    Console.WriteLine(result.Require<Answer>().Data.Text); // WHY DID SPEND JUMP IN Q2?
    Console.WriteLine(result.Hash);                        // sha256 состояния
}
```

Запуск демо и тестов:

```bash
dotnet run --project examples/Reactifact.Demo
dotnet test
```

Демо печатает тот же ответ, что и `reactifact demo` из Python-версии:

```text
answer   Q2 cloud spend was $45,000 against a $40,000 budget (+12.5%) — exceeds the 10% policy threshold. CFO approval is required before the quarter is closed.
citations budget.csv, transactions.csv, policy.md
context sha256 bfdc25b8...
re-run         identical ✓
trace          3 spans · 4 generations · 44.1 ms
```

### VS Code: навигация по исходникам

В репозитории лежит готовая конфигурация `.vscode`:

- `extensions.json` рекомендует `ms-dotnettools.csdevkit`, `ms-dotnettools.csharp`
  и `ms-dotnettools.vscode-dotnet-runtime` (при наличии `code` CLI они уже
  установлены);
- `settings.json` закрепляет `"dotnet.defaultSolution": "Reactifact.sln"` —
  классический `.sln` лежит рядом с `.slnx` с тем же набором проектов, чтобы
  Roslyn/C# Dev Kit гарантированно загружали workspace;
- в Solution Explorer / редакторе работают `F12` (Go to Definition),
  `Ctrl+Click`, `Alt+F12` (Peek), `Shift+F12` (Find All References),
  `Ctrl+T` (Go to Symbol) — включая переходы из тестов и примеров в `src/`;
- `tasks.json`: `build`, `test`, `format`, `format-check`, `run demo`,
  `run devops example` (`Ctrl+Shift+B` — сборка);
- `launch.json`: отладка `Demo` и `DevOps example` по `F5` (тесты удобно
  отлаживать через Testing в C# Dev Kit).

Если после открытия папки решение не подхватилось, выполните
`Developer: Reload Window` или `Dotnet: Open Solution` и выберите
`Reactifact.sln`.

## Что уже работает

| Область | Реализовано |
| --- | --- |
| Артефакты | `Artifact<T>` — иммутабельный хэндл `(id, версия, content hash)`; равенство по идентичности; `ArtifactTypes` с явной регистрацией и `[ArtifactType("...")]` |
| `Context` | `Create` (идемпотентный), `Update` с optimistic concurrency (`ArtifactConflict`), `Delete`, `Touch`, история версий, `Clone`/`Branch`, `Merge` с политиками конфликтов (`FailOnConflict`/`PreferCurrent`/`PreferOther`), коммиты, события; для узлов доступен только `IReadOnlyContext` |
| Патчи | `Patch`/`ApplyPatch` — атомарно, no-op не создаёт коммит; `Create` с занятым id = refresh |
| Provenance | `RelationName` (все 8 значений как string-backed типы) + `Relations` (константы и `All`/`DefaultRelations`), `Link/Unlink`, `Related`, `Incoming`, `Why` (BFS), `Sources` (по `Locator`), автоматические рёбра из триггерных портов |
| Хеши | Канонический JSON (сортировка ключей, инвариантная культура, нормализация чисел), `Hashing`, `ContextHashing` |
| `Flow` | `Input<T>`, `Watch<T>`, `Node<TOut>` (sync/async), `Output`, `Describe`, `Mermaid`, `Validate`, `Compile` → `CompiledFlow`, `BuildApplication` |
| Порты | `Created/Updated/Changed/Deleted`, `Readonly`, `Where`, `Debounce`, `Subclasses`, `Optional`, `Many`, `Case<U>`, `Unscoped` |
| Композиция | `flow.AnyOf(...)` (одинаковый тип или смешанные типы через `GetAny`), `flow.Join(...)` (коррелированный all-of 2–3 портов по ключу), `Scope` (`ByField`+алиасы, `ByKey`, `WithOwner`) на узле + `Unscoped()` на привязке |
| Ввод узла | `ctx.Get/Value/GetAll/TryGet` по имени привязки **или по экземпляру `Port`** (без строкового ключа) |
| Runtime | Генерации → матчинг событий → снимок → исполнение → коммит в порядке приоритета; реальный параллелизм (`MaxConcurrency`, включая синхронные узлы), отмена соседей при fail-loud, `IsolateErrors`, `NodeExecutionException` |
| Стадии | `flow.Stage(name, reopen, wake)` с барьером quiescence, `wake: Turn/Context/Events` и повторным входом |
| Бюджеты | `Budget { MaxRuns, MaxIterations, MaxDuration }`; исходы `Completed`, `BudgetRunsExceeded`, `BudgetTimeExceeded`, `IterationsExhausted` |
| HITL | `ctx.Ask<TAnswer>(...)` (`NodeContext<TOut>`) → `PendingQuestion` без привязки к типу выхода узла; `NodeOutput.Human<T>(...)` (совместимость); `Context.ResolveQuestion(...)`; на следующем запуске bridge создаёт типизированный ответ и будит нижестоящие узлы |
| Progress | `ctx.Progress(message, ProgressKind?, data?)` — эфемерные статусы узлов/агента/инструментов (аналог Python `Progress`); `ProgressKind` дополнен `Status`/`Agent`/`Tool`; `ProgressEvent.Data`; `ToolLoop`/`AddToolAgent` публикуют `Thinking…`, `Running tool …`, `Waiting for approval …`; `ctx.AsProgress(kind?, data?)` → `IProgress<string>` для доменных функций/сервисов (несколько шагов без зависимости от Reactifact) |
| Node helpers | `NodeContext<TOut>` передаётся в лямбду/метод `flow.Node<TOut>` (method group поддерживается); `ctx.Ask<TAnswer>` возвращает `NodeOutput<TOut>`, `ctx.Outbox(...)` — idempotent `PendingAction` (можно продолжать узел), `ctx.Create/Update/Delete/Link/Unlink`, `ctx.Output`, `ctx.None`; низкоуровневые `ctx.Effects`/`NodeOutput.Human/Outbox` остаются |
| `[Node]` binding | method group без `NodeContext`: `flow.Node<Out>(method, Inputs.Of(...))` или `flow.Node<Out>("name", method, ...)`; авто-инъекция входов по имени (`Artifact<T>`/`T`/`IReadOnlyList<...>`), `[FromInput]`/`[FromService]`, `Progress`, `IProgress<string>`, `Human<TOut>`, `Outbox`, `NodeContext` (опционально), `CancellationToken`, `IReadOnlyContext`, `RuntimeResources`, `ArtifactEvent`, сервисов `RuntimeResources`; `[Node]` — маркер без параметров, имя из метода/аргумента; возврат `T`/`T?`/`NodeOutput<T>`/`Task`/`ValueTask` (`null` → `NodeOutput<T>.None`); compile-time source generator `Reactifact.Generators` для доступных сигнатур + reflection-fallback; `[FromInput]` отсутствующий binding ловится при регистрации |
| Ресурсы и DI | `RuntimeResources` (typed registry, `ResourceKey<T>`, строковые extras, `Register/Get/Require/Has`, `WithOverride`, `WithServices`, `IdFactory`, `DisposeAsync` LIFO, `ResourceScope`), `RunConfig.Resources`/`Services`/`ResourcesFactory`, `ResourceContext` + `Application.WithResourceContext`, `Application.WithResources/WithServices/Override<T>`, `NodeContext.Resources`, `ctx.GetService<T>/TryGetService<T>`, `MissingResourceException` |
| Outbox | `NodeOutput.Outbox<T>(payload, idempotencyKey, kind?, id?)` → `PendingAction` `action:{key}`; `RunConfig.Dispatcher` (`IOutboxDispatcher`), `OutboxRetry` (`OutboxRetryPolicy`: `MaxAttempts`, `InitialDelay`, `BackoffMultiplier`), `OnDispatchError`; `ActionStatus` (`Pending/Dispatched/Failed`), `Attempts`, `Error`, `PayloadType` (типизированный payload после `ContextSerializer`); `Context.PendingActions()`, `Context.RetryAction(id)` |
| AI-интеграция | `Reactifact.AI` **без `Microsoft.Extensions.AI`**: свои `ILLMProvider`/`LLMTool`/`ToolLoop`/`AddToolAgent` (HITL-пауза), `LLMTools.FromObject/Function` + `LLMToolCatalog`, `TracingLLMProvider`/`WithTracing`, `LLMChat.AskAsync`, `FakeLLMProvider`, провайдеры `OpenAICompatibleLLMProvider` (tools + SSE), `AnthropicLLMProvider`, `GeminiLLMProvider`, `OllamaLLMProvider`, `LLMProviderException`; декларативные `LLMSpec`/`EmbeddingSpec` (`FromMapping`/`FromEnvironment`/`DetectEnvironment`/`Build`/`BuildRequired`/`Describe`), `ProviderConfigException`, `ResilientLLMProvider`/`ResilientEmbedder` (timeout/retry/backoff/pacing), `DotEnv`, `IEmbedder`/`OpenAICompatibleEmbedder`, recipes `PromptTemplate`, `StructuredLLM`/`LLMStructuredOutputException`, `AddLLMStep`, `ApprovalInterpreter`; опциональный пакет `Reactifact.AI.Microsoft` содержит legacy-мост (`IChatClient`, `AgentTools`, `ToolCatalog`, `AgentChat`, `TracingChatClient`, `FakeChatClient`, `ReplayChatClient`, `OpenAICompatibleChatClient`) |
| Сценарии (`ScenarioLab`) | `ScenarioLab`/`Scenario`: seed, `Stub<T>`, `Fault<T>(exception)`, `WithDispatcher`, `WithBudget`, ожидания (`Expect<T>`, `ExpectAbsent`, `ExpectOutcome/Runs/Errors`, `ExpectRelation`, `ExpectException`), `ExpectGolden`; агрегация ошибок в `ScenarioAssertionException` |
| Eval | `Metrics` (`Exact`, `Text`, `Numeric`, `Contains`, `Json`/`JsonDiff`, `CitationScore`/`Citations`), `EvalDataset`/`EvalCase`, `EvalRunner` поверх `ScenarioLab`, `EvalReport` (`PassRate`, `MeanScore`, `ToJson()`, `EnsurePassed()`), `EvalFailedException` |
| Chat engine | `Chat` (`Reactifact`): `StreamAsync` (transport-neutral `session` → `status`/`tool`… → `message`), `InvokeAsync`, `HistoryAsync`, `DeleteSessionAsync`; per-session `SemaphoreSlim` lock; fallback reply on turn failure; `ChatConfig` (`Store`, `SeedFactory`, `PendingAnswerFactory`, `ReplyFactory`, `DataFactory`, `HistoryFactory`, `Memory`, `FallbackReply`); `ChatTranscript`; `ChatMemory` (`Keep`/`Summarize`/`BuildSummary`/`DigestId`, rolling `ChatDigest` pruning) |
| AI tooling v0.36 | typed lifecycle events `ToolLoopEvent` (`RoundStarted`, `RoundEnded`, `ToolCallsReady`, `TextDelta`, `ReasoningDelta`, `ToolCallDeltaEvent`, `ToolCallStarted`, `ToolResultReady`, `ObservationsFolded`, `FinalAnswer`), `ToolLoop.RunEventsAsync`, streaming mode, `ToolPolicy`/`DefaultToolPolicy`, per-round `ToolSelector`, `MaxObservationChars`/`KeepRecentObservations`, `ObservationStore`/`ObservationStoreCompactor` + read tool, `TraceScenario`/`ScenarioLab.FromTrace`; provider parity: `LLMResponse.Reasoning`/`LLMStreamEvent.Reasoning`, native `response_format` для OpenAI-compatible/Anthropic/Gemini, structured output |
| PostgreSQL (`Reactifact.Postgres`) | `PostgresSessionStore` (`reactifact_sessions`) и `PostgresTraceStore` (`reactifact_traces`, JSONB, save order): Npgsql 11, схема по умолчанию `reactifact`, `schema: "public"`/`schema: null`, проверка простого идентификатора и legacy-schema guard, автоматическое создание схемы/таблиц; интеграционный тест через `REACTIFACT_TEST_POSTGRES` |
| Trace redaction | `IRedactor`, `RegexRedactor` (email/SSN/IBAN/bearer/API keys), `NoopRedactor`; `RuntimeResources.Redactor` применяется только к тексту трасс (`ArtifactRef.Data`, LLM messages/response/reasoning, tool args/output/errors), не к живому `Context` |
| Prompt masking (`Reactifact.Masking`) | `MaskingLLM` поверх `ILLMProvider`: `RegexDetector` (email/SSN/IBAN/bearer/API-key), `DictionaryDetector` с нормализацией слов/алиасами и `MaskStorage.Memory`/`Sqlite`, `MaskingPolicy` (`Allow`/`Mask`/`Block` по kind и ролям), детерминированные `PlaceholderCodec`/`MaskVault` (HMAC, per-request vault), `StreamUnmasker`, JSON-aware restore, `MaskEvent`, fail-closed `MaskBlockedException`/`MaskLimitExceededException` |
| MCP (`Reactifact.Mcp`) | **Клиент:** `McpClient.ConnectHttpAsync`/`ConnectStdioAsync`: initialize/notifications, cached/refreshable `LLMTool` wrappers с `prefix=` и destructive annotations, `CallToolAsync`, resources/templates/read, prompts/list/get, `AttachAsync`; `McpHttpTransport` (JSON и SSE, session/protocol headers), `McpStdioTransport`. **Сервер:** `McpServer` — JSON-RPC `initialize`/`ping`/`tools/list`/`tools/call`/`resources/templates/list`/`resources/read`/`prompts/list`, проброс `LLMTool` с inputSchema/destructiveHint и `Context` как `context://artifacts/{type}`/`context://artifact/{id}`, `ServeStdioAsync` |
| ASP.NET Core адаптер | пакет `Reactifact.AspNetCore`: `MapReactifact(...)` → `POST /run`, `POST /stream` (SSE), `GET /contracts` (HTML-шаблон Python-паритета), `GET /api/contracts`, `/contracts/describe`, `/contracts/mermaid`, `/contracts.md`, `GET /traces` (Python-паритетный HTML dashboard), `/traces/{id}`, `/sessions`, `/sessions/{id}`, `/hitl`, JSON `/api/traces*`, `/api/ui/*` (фильтры/теги/сессии/HITL/diagram/compare/export); `/traces/assets/app.css` и `favicon.svg`; `GET /ui` редиректит на `/traces`; `MapReactifactChat(...)` → legacy `POST /chat`, `POST /chat/stream`, `GET /chat/history/{sessionId}` + canonical **`POST /api/chat/stream`** (SSE `session`/`status`/`tool`/`message`/`error`), `POST /api/chat`, `GET/DELETE /api/runs/{sessionId}` (алиасы `/runs/{sessionId}`), всё через общий `Chat` engine; `ReactifactApiOptions` (`SeedType`, `PathPrefix`, `TraceStore`, `CollectTraces`, `IncludeTrace`, `TemplateDirectory`, `TraceColumns`) |
| Пример `Reactifact.DevOps` | свои доменные record'ы, интерфейсы клиентов + фейки, чистые доменные функции `DevOpsDomain`, тонкие узлы-адаптеры, роутинг через `Port.Where`, `AnyOf`-fan-in, DI через `ctx.GetService<T>()`; CLI-демо и web-чат (`DevOpsServer`, `MapReactifactChat`, новые `/traces`/`/sessions`/`/hitl`, `/contracts/mermaid`, колонки Domain/Summary через `TraceColumns`); при настроенном `.env`/`appsettings.json`/env — LLM-агент (`BuildAgentApplication`) с `kubectl_get`/`gitlab_pipeline`/`ansible_last_failure`/`kubectl_restart` и approval-паузой |
| Пример `Reactifact.Support` | порт Python support: `Question → lookup-order (@tool fetch_order) + retrieve-policy → Join → decide → reply / approval → finalize`, менеджерский approval через `PendingQuestion`, опциональный LLM только перефразирует проверенные факты, CLI-демо и веб-чат UI + новые `/traces`/`/sessions`/`/hitl` |
| CLI (`Reactifact.Cli`) | dotnet-tool `reactifact`: `run` (загрузка `Application`/`CompiledFlow`/`Flow` из сборки по `--assembly`/`--type`/`--member`, сид из `--seed`/`--seed-file`/stdin/`--context`, бюджет, `--json`, `--trace`), `contracts` (wiring JSON/`--mermaid`/`--describe`), `traces` (SQLite store: список/`--latest`/`--id`), `version`, `help` |
| Effects | `ctx.Effects.Create/CreateOnce/Upsert/Update/Delete/Link/Unlink` + `NodeOutput<T>.None` |
| Результаты узлов | `NodeOutput.Create` (create/refresh), `Updated`, `Deleted`, `Human`, `NodeOutput<T>.None`, `ProvenanceLink` |
| Время | `Context(TimeProvider)` — тестируемые детерминированные метки времени |
| Контракты | `flow.Wiring()` / `CompiledFlow.Wiring()` — `WiringReport` (входы, выходы, узлы, привязки, стадии, рёбра); `WiringJson()` |
| Трассы | `RunConfig { Traces = true }` → `RunResult.Trace` (`RunTrace`: генерации, `NodeSpan`, `ToolCallSpan`, `LlmCallSpan` с model/promptTokens/completionTokens/succeeded/error/duration); `ITraceStore` / `InMemoryTraceStore` / `SqliteTraceStore` |
| Персистентность | `ContextSerializer` (`ToSnapshot`/`FromSnapshot`, `ToJson`/`FromJson`, `SaveFile`/`LoadFile`) — активные и удалённые артефакты, история версий, provenance, события, коммиты; валидация типов и content hash |
| Сессии | `ISessionStore`: `InMemorySessionStore`, `FileSessionStore` (атомарная запись, безопасные имена), `SqliteSessionStore` (пакет `Reactifact.Sqlite`) |
| Replay и история | `Replay.Verify/VerifyAsync` (прогон → восстановление из снимка → повторный прогон → сравнение хешей/исходов); `Context.At(version)` — состояние после указанного коммита |
| Наблюдаемость | `ReactifactTelemetry.Source` (`ActivitySource` «Reactifact»): активности `reactifact.run` / `reactifact.generation` / `reactifact.node` с тегами и error-статусами; `RunConfig.Progress` (`IProgress<ProgressEvent>`) — live-события запуска, генераций и узлов |

## Модель в двух словах

- **Узлы** — обычные лямбды или методы, получающие `NodeContext`. Входы
  читаются типизированно: `ctx.Value<T>(port)` (если в `inputs` передан тот же
  экземпляр порта) или `ctx.Get<T>("name")` / `ctx.GetAll<T>("name")` /
  `ctx.TryGet<T>("name")`.
- **Рёбра** — `Port<T>`: объявляют тип артефакта, событие жизненного цикла и
  условия. Привязка явная: `Inputs.Of(("question", question), ...)`.
- **Планировщик** ничего не знает о «переходах»: узел запускается, когда
  появилось событие, совпавшее с его триггерным портом, и разрешились все
  обязательные входы.
- **Состояние** — `Context`: узел не мутирует его (видит только
  `IReadOnlyContext`), а возвращает результат (`NodeOutput<T>` с неявной
  конверсией из `T`) или пишет в `ctx.Effects`. Runtime собирает один `Patch`
  на узел и коммитит генерацию после того, как все узлы генерации завершились
  (snapshot isolation).
- **Прямые мутации** `Context.Create/Update/Delete` — это некоммитируемое
  seed/setup-состояние: они не создают `Commit` и не двигают `Context.Version`.
  Коммитируемые переходы всегда идут через `ApplyPatch`.
- **Доказательства**: `result.Hash`, `Context.Relations(...)`,
  `Context.Why(...)`, `Context.Sources(...)`.

### Пример с портами и стадиями

```csharp
var flow = new Flow("approval");
var question = flow.Input<Question>();
var extract = flow.Stage("extract");
var decide = flow.Stage("decide", reopen: true);

var facts = extract.Node<Facts>(
    "extract_facts",
    ctx => new Facts(ctx.Value<Question>(question).Text.Length),
    Inputs.Of(("question", question.Where(q => q.Text.Length > 0))));

var approval = decide.Node<Answer>(
    "approve",
    ctx => ctx.Value<Facts>(facts).Length > 100
        ? NodeOutput.Human<Answer>("Approve long request?")
        : new Answer("auto-approved"),
    Inputs.Of(("facts", facts), ("question", question.Readonly())));
flow.Output(approval);
```

### Контракты и трассировка

```csharp
var flow = DemoPipeline.BuildFlow();           // например, демо-пайплайн
WiringReport wiring = flow.Wiring();           // статический контракт графа
string json = flow.WiringJson();               // то же в JSON

var app = flow.BuildApplication(new RunConfig
{
    Traces = true,
    TraceStore = new InMemoryTraceStore(),
});
var result = await app.RunAsync(initialContext);

foreach (var span in result.Trace!.Spans)
{
    Console.WriteLine($"{span.Generation}.{span.Index} {span.Node} " +
        $"{span.Trigger?.Type} reads={span.Reads.Count} writes={span.Writes.Count} " +
        $"committed={span.Committed} {span.DurationMs:F1}ms");
}
```

`WiringReport` содержит `Inputs`, `Outputs`, `Nodes` (с `BindingWiring`:
тип, событие порта, trigger/optional/many/debounce/subclasses), `Stages` и
`Edges` (источник — вход или узел — и целевая привязка). `RunTrace` фиксирует
каждую генерацию (события, сколько запланировано/закоммичено) и каждый
`NodeSpan`: триггер, прочитанные артефакты (`ArtifactRef`), записанные id,
`Committed`, `Succeeded`, `Isolated`, `Error`, `OutputKind`, `StartedAt`,
`DurationMs`. Сбой `ITraceStore.Save` игнорируется — наблюдаемость не должна
ломать бизнес-запуск.

### Персистентность, сессии и replay

```csharp
// Сессии: InMemory / File / SQLite (пакет Reactifact.Sqlite)
ISessionStore store = new FileSessionStore("/var/lib/myapp/sessions");
store.Save("user:42", context);
var restored = store.Load("user:42")!;              // тот же context_hash

// Полный снимок контекста в JSON или файл
string json = ContextSerializer.ToJson(context);
var fromJson = ContextSerializer.FromJson(json);
ContextSerializer.SaveFile(context, "/tmp/run-42.json");

// Проверка воспроизводимости: снимок сида → прогон → восстановление → прогон
var report = await Replay.VerifyAsync(app, DemoPipeline.Seed(), expectedHash: result.Hash);
if (!report.Verified)
    throw new InvalidOperationException($"{report.ActualHash} != {report.ReplayedHash}");

// Состояние после коммита N (0 — сид до первого коммита)
var at2 = context.At(2);
```

`ContextSerializer` сохраняет активные и удалённые артефакты, историю версий
(с `CommitId`), provenance-рёбра, очередь событий и журнал коммитов. При
восстановлении проверяется, что тип зарегистрирован
(`ArtifactTypes.Register<T>()`; встроенные `PendingQuestion`/`PendingAction`/
`Deletion` регистрируются автоматически) и что payload совпадает с
сохранённым content hash; неизвестный тип или подмена данных дают
`ContextSerializationException`. `FileSessionStore` пишет атомарно (временный
файл + `File.Move`) и кодирует id сессии, поэтому подходят любые строки.
`SqliteSessionStore`/`SqliteTraceStore` живут в отдельном пакете
`Reactifact.Sqlite`, чтобы ядро оставалось без внешних зависимостей.

### Наблюдаемость

```csharp
// OpenTelemetry: подключается стандартный ActivityListener или OpenTelemetry SDK
using var listener = new ActivityListener
{
    ShouldListenTo = source => source.Name == ReactifactTelemetry.SourceName,
    Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
};

var progress = new Progress<ProgressEvent>(evt =>
    Console.WriteLine($"{evt.Kind} gen={evt.Generation} node={evt.Node} {evt.Message}"));

var app = flow.BuildApplication(new RunConfig
{
    Traces = true,
    Progress = progress,
});
var result = await app.RunAsync(seedContext);
```

Активности образуют иерархию `run → generation → node`: на `run` пишутся
`flow`, `outcome`, `runs`, `iterations`, `errors`, `hash`; на `generation` —
`events`, `scheduled`, `committed`; на `node` — имя, стадия, приоритет,
триггер, `output.kind`, `succeeded`/`isolated`, а ошибки выставляют
`ActivityStatusCode.Error`. Без зарегистрированного слушателя стоимость —
null-check. `IProgress<ProgressEvent>` синхронно получает события
`RunStarted`, `GenerationStarted`, `NodeStarted`, `NodeCompleted`,
`GenerationCompleted`, `RunCompleted`; исключения в sink-е подавляются и не
ломают запуск.

### Композиция: AnyOf, Join, Scope и Branch/Merge

```csharp
// AnyOf: пробуждение по любому из альтернативных портов
var either = flow.AnyOf(primaryPort, fallbackPort);          // один тип payload, ctx.Value<Signal>("signal")
var mixed = flow.AnyOf(orderPort, paymentPort);              // разные типы, ctx.GetAny("input")

// Join: коррелированный all-of барьер по ключу; оба порта обязательны в inputs
var (orderIn, paymentIn) = flow.Join(
    orders, payments,
    order => order.OrderId,
    payment => payment.OrderId);
var receipt = flow.Node<Receipt>(
    "receipt",
    ctx => new Receipt(ctx.Value<Order>("order").OrderId + ":" + ctx.Value<Payment>("payment").Amount),
    Inputs.Of(("order", orderIn), ("payment", paymentIn)));

// Scope: входы коррелируются с триггером по публичному полю/свойству payload
var answer = flow.Node<Answer>(
    "answer",
    ctx => new Answer(ctx.Value<Memory>("memory").Text),
    Inputs.Of(("question", questionPort), ("memory", memoryPort.Readonly())),
    scope: "QueryId");
var history = flow.Node<Answer>(
    "history",
    ctx => new Answer(string.Join(",", ctx.GetAll<Memory>("memories").Select(m => m.Data.Text))),
    Inputs.Of(("question", questionPort), ("memories", memoryPort.Many().Readonly().Unscoped())),
    scope: "QueryId");

// Ветвление и слияние контекстов
var branch = context.Branch();                       // изолированная копия
var merged = branchA.Merge(branchB);                 // FailOnConflict (по умолчанию)
var other = branchA.Merge(branchB, MergePolicy.PreferOther);
```

- `AnyOf<T>(params Port<T>[])` работает для одного типа payload; `AnyOf(params Port[])`
  возвращает `Port<object>` для смешанных типов, значение читается через
  `GetAny/GetAllAny`. События выбираются портами-листьями (`.Created()`,
  `.Updated()`, `Where(...)`).
- `Join` поддерживает 2 и 3 порта с явными селекторами ключа. Пока для ключа
  нет артефакта хотя бы одного участника, узел не запускается; полная группа
  по умолчанию дебаунсится (`debounce: true`) — одно пробуждение на
  генерацию. Валидация требует привязать все порты группы. Ключи `null`
  нормализуются в пустую строку.
- `scope: "Field"` на узле фильтрует все обязательные входы (кроме помеченных
  `Unscoped()`) по значению этого публичного свойства/поля из payload
  триггерного артефакта; отсутствие поля у триггера — ошибка с именем поля.
- `Merge` объединяет активные артефакты и provenance в новую копию контекста
  и пишет один коммит с автором `merge`; исходные контексты не меняются.
  Конфликт — одинаковый id с разным типом/содержимым.

### Агенты: DI, Outbox и Microsoft.Extensions.AI

```csharp
// DI-сервисы: любой IServiceProvider (например, Microsoft.Extensions.DependencyInjection)
using var services = new ServiceCollection()
    .AddSingleton<IChatClient>(new FakeChatClient("model says hi"))
    .BuildServiceProvider();

var app = flow.BuildApplication(new RunConfig { Services = services });
var overridden = app.Override<IChatClient>(new FakeChatClient("override")); // без пересборки flow

// В узле:
//   var client = ctx.GetService<IChatClient>();   // MissingResourceException, если сервиса нет
//   var maybe = ctx.TryGetService<IOptional>();   // null, если не зарегистрирован

// Outbox: узел фиксирует намерение, runtime доставляет его после коммита
var notify = flow.Node<Notification>(
    "notify",
    ctx => NodeOutput.Outbox(
        new Notification("notify:" + ctx.Value<Seed>("seed").Text),
        idempotencyKey: "notify:1"),
    Inputs.Of(("seed", seed.Changed())));
var outboxApp = flow.BuildApplication(new RunConfig { Dispatcher = new MyDispatcher() });

// Microsoft.Extensions.AI: инструменты и чат
AIFunction greet = AgentTools.Function(
    (string name) => "Hello " + name, "greet", "Greets a person by name");
var reply = await AgentChat.AskAsync(fakeClient, "hi", tools: [greet], instructions: "be brief");
var withTools = fakeClient.WithTools(maxIterations: 8);   // FunctionInvokingChatClient
var replay = new ReplayChatClient(new FakeChatClient("r1"), "chat.jsonl"); // запись/воспроизведение
```

- **DI.** `RunConfig.Services` — стандартный `IServiceProvider`; `Application.Override<T>`
  добавляет переопределение поверх текущего провайдера, `WithServices` заменяет
  провайдер целиком. Сервисы резолвятся из корневого провайдера (scope на
  запуск не создаётся).
- **Outbox.** `NodeOutput.Outbox<T>` создаёт `PendingAction` с id
  `action:{idempotencyKey}` идемпотентно: повторная генерация того же ключа
  (даже после `dispatched`/`failed`) не создаёт новый интент. Диспетчер
  вызывается после коммита генерации (и в конце запуска для восстановленных
  контекстов) в порядке создания; успех → `dispatched`. Без диспетчера интенты
  остаются `pending`; `Context.RetryAction(id)` возвращает `failed` в
  `pending` для следующего прохода.
  - **Ретраи/бэкофф:** `RunConfig.OutboxRetry` (`MaxAttempts`, `InitialDelay`,
    `BackoffMultiplier`, экспоненциальная задержка `DelayBeforeRetry`);
    промежуточные ошибки сохраняются в `PendingAction` (`Pending`, `Attempts`,
    `Error`) и не прерывают запуск; после исчерпания попыток статус `Failed`,
    вызывается best-effort `OnDispatchError(action, exception)`, затем исходное
    исключение пробрасывается.
  - **Типизированный payload:** `NodeOutput.Outbox<T>` пишет `PayloadType`
    (стабильный id типа), `ContextSerializer` восстанавливает `Payload` как
    исходный тип после snapshot/restore, а не как `JsonElement`; `Attempts`
    входит в состояние артефакта и сохраняется между запусками.
  - Отметки статуса пишутся коммитом с автором `outbox`.
- **AI.** Основной слой — `Reactifact.AI` без внешних AI-зависимостей:
  свои контракты `ILLMProvider`/`LLMTool`, `ToolLoop` и рецепт
  `AddToolAgent`; провайдеры реализуют `ILLMProvider` и регистрируются как
  typed-ресурс (`resources.Register<ILLMProvider>(provider)` или
  `RunConfig.Services`). Опциональный пакет `Reactifact.AI.Microsoft` хранит
  legacy-мост к `Microsoft.Extensions.AI` (старые `AgentTools`/`ToolCatalog`/
  `AgentChat`/`IChatClient`-обёртки в том же namespace `Reactifact.AI`).

### ScenarioLab: сценарии, стабы, фолты и golden

```csharp
var lab = new ScenarioLab(app);

var result = await lab.Scenario("happy path")
    .Seed(new Seed("world"), "seed:1")
    .Stub<IGreeter>(new ShoutGreeter())               // подмена сервиса
    .WithDispatcher(dispatcher)                       // outbox-диспетчер сценария
    .WithBudget(new Budget { MaxRuns = 5 })
    .Expect<Answer>(a => a.Data.Text == "HEY:WORLD", "stub overrides DI")
    .ExpectRelation<Answer, Seed>(Relations.DerivedFrom)
    .ExpectOutcome(RunOutcome.Completed)
    .ExpectRuns(1)
    .ExpectErrors(0)
    .ExpectGolden("tests/golden/happy.json")
    .RunAsync();

// Сценарий с ожидаемой ошибкой и инъекцией сбоя
var failure = await lab.Scenario("model down")
    .Seed(new Prompt("hi"))
    .Fault<IChatClient>(new InvalidOperationException("model down"))
    .ExpectException<InvalidOperationException>(ex => ex.Message == "model down")
    .ExpectAbsent<Draft>()
    .RunAsync();

var result2 = lab.Run("one-liner", s => s
    .Seed(new Seed("world"))
    .Stub<IGreeter>(new ShoutGreeter())
    .Expect<Answer>(a => a.Data.Text == "HEY:WORLD"));
```

- `ScenarioLab` строит каждый сценарий от базового `Application`: включает
  трассировку (`WithTraces(true)`), применяет стабы/фолты через
  `Application.Override<T>`, диспетчер и бюджет; каждый запуск получает свежий
  `Context` с зёрнами.
- `Stub<T>(instance)` подменяет сервис целиком. `Fault<T>(exception)` создаёт
  `DispatchProxy` для интерфейса `T`, бросающий исключение при любом вызове
  (ошибка узла приходит как `NodeExecutionException` с исходным исключением
  внутри).
- Ожидания не останавливаются на первой ошибке: все провалы собираются в
  `ScenarioAssertionException` (`Failures`, `Result`). `ExpectException<T>`
  ищет исключение по всей цепочке `InnerException`.
- `ExpectGolden(path, createIfMissing)` сравнивает детерминированный
  `ScenarioResult.GoldenJson`: `name`, `outcome`, `hash`, `runs`, `iterations`,
  `errors`, `error`, отсортированные артефакты (с `data`), `relations`,
  `actions`, `questions`, `spans` — **без** меток времени и длительностей.
  `createIfMissing: true` создаёт файл, `REACTIFACT_UPDATE_GOLDENS=1`
  перезаписывает существующий.
- `ScenarioResult` даёт `Context`, `Run`, `Trace`, `Error`, `Outcome`, `Runs`,
  `Iterations`, `Errors`, `Hash` и `GoldenJson`.

### Eval: метрики, датасеты и отчёты

```csharp
var runner = new EvalRunner(new ScenarioLab(app));
var dataset = new EvalDataset<string, string>("uppercase",
[
    new EvalCase<string, string>("ok1", "hi", "HI"),
    new EvalCase<string, string>("bad", "bye", "WRONG"),
]);

var report = await runner.RunAsync(
    dataset,
    (scenario, input) => scenario.Seed(new Prompt(input)),   // конфигурация сценария на кейс
    result => result.Context.Latest<Draft>()!.Data.Text,     // извлечение факта
    (actual, expected) => Metrics.Text(actual, expected));   // метрика

report.Total;        // 2
report.Passed;       // 1
report.Failed;       // 1
report.PassRate;     // 0.5
report.MeanScore;    // 0.5
report.AllPassed;    // false
Console.WriteLine(report.ToJson());   // детерминированная сводка
report.EnsurePassed();                // бросит EvalFailedException со ссылкой на report
```

- **Метрики (`Metrics`)**: `Exact`, `Text` (нормализация пробелов по
  умолчанию), `Numeric` (допуск), `Contains`, `Json`/`JsonDiff`
  (структурное сравнение: порядок ключей и пробелы игнорируются, числа
  сравниваются по значению — `1` равно `1.0`, массивы по индексу; отличия
  `changed`/`missing`/`unexpected` с JSON-путём), `CitationScore`/`Citations`
  (precision/recall/F1 по множествам, `Missing`/`Extra`, `ignoreCase`).
  Метрика возвращает `MetricResult(Name, Score 0..1, Passed, Detail)`.
- **Датасеты**: `EvalDataset<TInput, TExpected>` с `EvalCase<TInput, TExpected>`
  (`Id`, `Input`, `Expected`); дубли id отклоняются. `EvalRunner.RunAsync`
  прогоняет кейсы последовательно как сценарии `{dataset}/{caseId}` через
  `ScenarioLab` (значит доступны стабы/фолты/сиды), извлекает фактическое
  значение, применяет метрику и агрегирует `EvalReport`. Ошибки сценария или
  извлечения значения не прерывают датасет: кейс получает `Error` и
  `Passed=false`.
- **Отчёт**: `EvalReport` содержит `Cases` в порядке датасета, `Total`,
  `Passed`, `Failed`, `PassRate`, `MeanScore` (кейсы без метрики = 0),
  `AllPassed`, `EnsurePassed()` → `EvalFailedException`, `ToJson()` —
  детерминированную сводку (name/counts/score/metric/detail/error/hash).

### HTTP-адаптер ASP.NET Core

```csharp
using Reactifact;
using Reactifact.AspNetCore;

var builder = WebApplication.CreateBuilder(args);
var web = builder.Build();

using var services = DevOpsFlow.BuildServices();
var reactifactApp = DevOpsFlow.BuildApplication(services);
web.MapReactifact(reactifactApp, options =>
{
    options.TraceStore = new InMemoryTraceStore(); // сервер сохраняет трейсы и отдаёт /traces + /api/ui/*
    // options.TemplateDirectory = "templates"; // необязательные override-файлы HTML/CSS без перекомпиляции
    options.PathPrefix = "/api/reactifact";        // необязательно
    // options.SeedType = typeof(CustomSeed);       // нужен, если у flow несколько типов входов
    // options.IncludeTrace = false;                // убрать trace из ответа /run
});

web.Run();
```

| Маршрут | Назначение |
| --- | --- |
| `POST /run` | JSON-сид в body → `RunResponse` (`flow`, `outcome`, `hash`, `runs`, `iterations`, `errors`, `durationMs`, `artifacts`, `relations`, `trace`) |
| `POST /stream` | то же тело → SSE: события `progress` (`ProgressEvent`), затем `result` (`RunResponse`) или `error` |
| `GET /contracts` | HTML-страница контрактов (редактируемый `contracts.html`), `GET /api/contracts` — `WiringReport` JSON |
| `GET /contracts/describe`, `GET /contracts/mermaid`, `GET /contracts.md` | текстовая схема, Mermaid и Markdown |
| `GET /traces`, `/sessions`, `/sessions/{id}`, `/hitl` | HTML-страницы Python-паритета из `templates/` (переопределяются через `TemplateDirectory`) |
| `GET /api/traces`, `/api/traces/latest`, `/api/traces/{id}` | JSON-трейсы из `TraceStore` (совместимый компактный контракт) |
| `GET /api/ui/*` | dashboard API: фильтры/поиск, теги/заметки, экспорт, сессии/timeline, HITL inbox, diagram/compare, artifact history |

Ошибки: невалидный JSON/пустое тело → 400 `{ "error": ... }`; ошибка узла →
500 `{ "error": ..., "node": ... }`. Сид создаётся через `Context.Create(object)`
по фактическому CLR-типу; `RunConfig.Services`/`Override` продолжают работать.

### Как собрать Flow со своими классами и доменными функциями (пример DevOps)

Полный рабочий пример — [`examples/Reactifact.DevOps`](examples/Reactifact.DevOps);
его схема повторяет подход Python-примера `devops`:

```text
examples/Reactifact.DevOps/
├── Models.cs         # доменные значения: UserRequest, RoutedProblem, InvestigationReport, FinalReply
├── Clients.cs        # IK8sClient / IGitLabClient / IAnsibleClient + Fake* реализации
├── DevOpsDomain.cs   # ЧИСТЫЕ доменные функции: Route, Investigate*Async, FormatReply
├── DevOpsFlow.cs     # сборка Flow: узлы-адаптеры, Where-роутинг, AnyOf-fan-in, DI
└── Program.cs        # запуск трёх запросов и печать ответа/трейса/контракта
```

Ключевая идея: **доменные классы и функции ничего не знают о Reactifact**, а
Flow — это тонкий слой адаптеров и связей:

```csharp
// 1. Доменная функция — обычный C#-код, тестируется без рантайма.
public static RoutedProblem Route(UserRequest request)
{
    var domain = request.Text.Contains("gitlab", StringComparison.OrdinalIgnoreCase) ? "gitlab" : "k8s";
    return new RoutedProblem(domain, request.Text, ExtractTarget(request.Text));
}

// 2. Узел-адаптер: typed-вход → доменная функция → типизированный артефакт.
var request = flow.Input<UserRequest>();
var routed = flow.Node<RoutedProblem>(
    "route",
    ctx => DevOpsDomain.Route(ctx.Value<UserRequest>(request)),
    Inputs.Of(("request", request)));

// 3. Роутинг без if-ов в графе: у каждого специалиста свой Where на RoutedProblem.
var k8s = flow.Node<InvestigationReport>(
    "investigate_k8s",
    async ctx => await DevOpsDomain.InvestigateK8sAsync(
        ctx.Value<RoutedProblem>("problem"),
        ctx.GetService<IK8sClient>(),         // клиент приходит из DI
        ctx.CancellationToken),
    Inputs.Of(("problem", routed.Created.Where(p => p.Domain == "k8s"))));

// 4. Остальные специалисты аналогичны (gitlab, ansible), а ответ собирается
//    через AnyOf: любой отчёт InvestigationReport будит узел reply.
var reply = flow.Node<FinalReply>(
    "reply",
    ctx => DevOpsDomain.FormatReply(ctx.Value<InvestigationReport>("report")),
    Inputs.Of(("report", flow.AnyOf(k8s, gitlab, ansible))));
flow.Output(reply);

// 5. Приложение: сервисы (интерфейсы клиентов) + трассировка + бюджет.
return flow.BuildApplication(new RunConfig
{
    Services = services, // IK8sClient/IGitLabClient/IAnsibleClient из ServiceCollection
    Traces = true,
    Budget = new Budget { MaxRuns = 20 },
});
```

Правила, которые здесь работают для любого вашего домена:

- **Доменные значения = артефакты.** Ваши обычные `record`/`class`
  (`UserRequest`, `InvestigationReport` и т.д.) не наследуют ничего от
  Reactifact. Тип артефакта — это CLR-тип; при необходимости стабильного id
  используется `[ArtifactType("my.report")]`.
- **Доменные функции = обычные функции/сервисы.** Их можно покрыть
  unit-тестами без Flow (см. `Domain_Functions_Work_Without_Flow_Or_Runtime` в
  тестах). Узел лишь читает вход через `ctx.Value<T>(...)` и возвращает
  результат (`NodeOutput.Create`/неявная конверсия).
- **Внешние зависимости = интерфейсы в DI.** Узел получает клиент через
  `ctx.GetService<IK8sClient>()`; в приложении регистрируются реальные или
  фейковые реализации, в тестах/сценариях — `Stub<T>`/`Override<T>`/`Fault<T>`.
- **Ветвление = предикаты на портах.** `routed.Created.Where(p => p.Domain == "k8s")`
  включает только нужного специалиста; контракт (`Wiring`) показывает эти
  рёбра.
- **Слияние альтернатив = `AnyOf`.** Несколько специалистов производят один
  тип отчёта, `reply` будится любым из них без ручных `if`.

### CLI (`reactifact`)

```bash
# собрать и установить локальным инструментом (или запускать через dotnet run)
dotnet pack src/Reactifact.Cli -c Release -o nupkgs
dotnet tool install --global --add-source nupkgs Reactifact.Cli

# запустить flow из своей сборки с JSON-сидом
reactifact run --assembly path/to/MyApp.dll --type MyApp.FlowHost --member BuildApp \
  --seed '{"text":"hello"}' --json --trace

# сид из файла/stdin или готовый сохранённый контекст
reactifact run --assembly MyApp.dll --type MyApp.FlowHost --seed-file seed.json
reactifact run --assembly MyApp.dll --type MyApp.FlowHost --context saved-context.json

# контракты и трассы
reactifact contracts --assembly MyApp.dll --type MyApp.FlowHost --member BuildFlow --mermaid
reactifact traces --db traces.db --latest
reactifact traces --db traces.db --id <trace-id>
```

- `--type` — полное или простое имя типа; `--member` — публичный статический
  `Application`/`CompiledFlow`/`Flow` (свойство, поле или метод без аргументов).
  Если `--member` не задан и кандидатов несколько, CLI выбирает единственный
  член, возвращающий `Application`; иначе просит указать `--member`.
- Сид: `--seed '<json>'`, `--seed-file <path>` или `--seed -` (stdin). Тип сида
  берётся из единственного типа входа flow, иначе задайте `--seed-type`.
  `--context <json>` запускает flow поверх сохранённого `Context` (удобно для
  много-входовых приложений вроде демо).
- `--max-runs`/`--max-iterations` переопределяют бюджет; `--json` печатает
  машиночитаемый результат (`flow/outcome/hash/runs/.../artifacts/relations`),
  `--trace` добавляет `trace`. Коды выхода: `0` — `Completed`, `3` — иной
  исход, `2` — ошибка аргументов/входа, `1` — ошибка выполнения.
- `traces --db <sqlite>` читает `SqliteTraceStore` (список, `--latest`,
  `--id`).

### RuntimeResources: типизированные ресурсы, владение и IdFactory

```csharp
using var services = new ServiceCollection()
    .AddSingleton<IChatClient>(new FakeChatClient("hi"))
    .BuildServiceProvider();

var resources = new RuntimeResources(
    services: services,                                  // fallback IServiceProvider
    idFactory: RuntimeResources.CounterIdFactory());     // детерминированные auto-id
resources.Register<IK8sClient>(new FakeK8sClient());     // ключ — CLR-тип
var replicaKey = new ResourceKey<Store>("replica");
var replica = resources.Register(replicaKey, new Store("replica"), owned: true);
resources.Set("tenant", "acme");                         // строковые extras

var app = flow.BuildApplication(new RunConfig { Resources = resources });
var overridden = app.Override<IK8sClient>(new OtherK8sClient()); // копия без мутации
var replaced = app.WithResources(new RuntimeResources(services));

// В узле:
var k8s = ctx.Resources.Require<IK8sClient>();           // typed / override / fallback
var maybe = ctx.TryGetService<IOptional>();              // null, если нет
var replicaStore = ctx.Resources.Require(replicaKey);    // именованный ресурс того же типа
var tenant = ctx.Resources.Get("tenant");                // extra

await using var scope = RuntimeResources.OpenScope(() => BuildResources());
// на выходе scope owned-ресурсы закрываются LIFO (IAsyncDisposable/IDisposable)
```

- **Приоритет разрешения:** typed-регистрация/override (`Register`, `Override<T>`,
  `WithOverride`, `ScenarioLab.Stub/Fault`) → fallback `IServiceProvider`
  (`RunConfig.Services`, `WithServices`). `RuntimeResources` сам реализует
  `IServiceProvider` и возвращает себя для `RuntimeResources`/`IServiceProvider`.
- **Типизированные ключи:** `ResourceKey<T>("имя")` позволяет держать несколько
  ресурсов одного CLR-типа (primary/replica); ключи равны по имени и типу.
- **Владение:** `Register(..., owned: true)` передаёт ресурс реестру.
  `DisposeAsync()`/`Dispose()` закрывают owned-ресурсы в обратном порядке
  регистрации (сначала `IAsyncDisposable`, затем `IDisposable`), собирают все
  ошибки в `AggregateException` и очищают список (повторный вызов безопасен).
  `WithOverride`/`WithOverrides`/`WithServices` создают копии, не забирая
  владение исходными ресурсами. `ResourceScope` (`OpenScope`/`OpenScopeAsync`)
  создаёт ресурсы на область и закрывает их на выходе.
- **IdFactory:** вызывается для auto-id артефактов без явного id
  (`Context.Create` без id, seed-артефакт `Application.RunAsync(seed)`).
  Приоритет: явный `id` → `IdFactory` → текущий content-addressed `AutoIds`.
  Идентификаторы узлов с триггером (`prefix:triggerId:hash`) остаются
  детерминированными и `IdFactory` не используют. `Context(resources)` и
  `Application.RunAsync(seed)` привязывают ресурсы к контексту.
- **Совместимость:** старые `RunConfig.Services`, `ctx.GetService<T>()` и
  `ScenarioLab.Stub/Fault` работают через `RuntimeResources`; DevOps-пример
  использует `ctx.Resources.Require<IK8sClient>()`.

### Типизированные kinds и Scope

```csharp
// Provenance: типизированные имена связей + сырые строки и кастомные имена
var link = new ProvenanceLink(RelationName.CalculatedFrom, source);
patch.Link(source.Id, RelationName.SupportedBy, claim.Id);
flow.Node<Answer>("answer", fn, inputs: ..., provenance: RelationName.MaterializedFrom);
// Relations.All / Relations.DefaultRelations — все 8 значений:
// supported_by, derived_from, extracted_from, materialized_from,
// resolved_from, calculated_from, refuted_by, contradicted_by

// HITL и outbox: вопросы, статусы и действия
NodeOutput.Human<Answer>("Approve?", QuestionKind.Approval);
if (pending.Data.Kind == QuestionKind.Approval && pending.Data.Status == QuestionStatus.Pending) { ... }
if (action.Data.Status == ActionStatus.Dispatched) { ... }
// QuestionKind: General/Approval/Approve/Clarify; QuestionStatus: Pending/Resolved/Answered;
// ActionStatus: Pending/Dispatched/Failed; кастомные строки ("refund", ...) допустимы

// Scope как в Python: поле с алиасами, свой селектор ключа, owner-aware
scope: Scope.ByField("QueryId", aliases: ["queryId"]);
scope: Scope.ByKey(data => data switch { Trigger t => t.Group, Entry e => e.Group, _ => null });
scope: Scope.ByField("QueryId").WithOwner(typeof(Question));
```

- `RelationName`, `QuestionKind`, `QuestionStatus`, `ActionStatus` — string-backed
  `readonly record struct` с JSON-конвертером: в JSON/снимках/хешах остаются
  те же строки (`"derived_from"`, `"approval"`, `"pending"`), неявные
  преобразования `string ↔ kind` сохраняют совместимость с сырыми строками и
  кастомными значениями (как Python `StrEnum`). `RelationName`/`Relations`
  дополнены `resolved_from`, `refuted_by`, `contradicted_by`.
- `Scope.ByField(field, aliases)` ищет поле/алиас в payload триггера и
  кандидатов; `Scope.ByKey(selector)` коррелирует произвольные типы;
  `WithOwner(typeof(T))` повторяет Python owner-семантику (триггер типа owner
  даёт scope-значение = его `Artifact.Id`; owner-артефакты матчатся по id,
  остальные — по полю). Строковый `scope: "QueryId"` работает через неявное
  преобразование; `.Unscoped()` на порту отключает фильтр; в контракте
  `NodeWiring.Scope` — имя поля или `key`.

### `@tool`-аналог: атрибут `[Tool]` над методом

В C# нет декораторов Python, поэтому роль `@tool` выполняет атрибут
`[Tool]` (плюс `[Injected]` для параметров из `RuntimeResources`). Раньше без
него использовали только делегат-обёртку:

```csharp
// было: делегат с замыканием на клиент
var kubectlGet = AgentTools.Function(
    (string resource, string ns) => k8s.GetAsync(resource, ns, CancellationToken.None),
    "kubectl_get", "Get the state of Kubernetes pods in a namespace.");
```

Теперь — обычный метод класса с внедрённым через конструктор клиентом (или
`[Injected]`-параметром из `RuntimeResources`):

```csharp
public sealed class K8sTools(IK8sClient k8s)
{
    [Tool(Name = "kubectl_get", Description = "Get the state of Kubernetes pods in a namespace.",
          Group = "k8s", Tags = ["read-only"])]
    public Task<K8sSnapshot> KubectlGetAsync(
        [Description("Resource kind, for example pods.")] string resource,
        [Description("Namespace to inspect.")] string namespaceName,
        CancellationToken cancellationToken = default) =>
        k8s.GetPodsAsync(namespaceName, cancellationToken).AsTask();

    [Tool(Name = "kubectl_restart", Description = "Restart a deployment.",
          Group = "k8s-mutating", Tags = ["mutating"],
          Destructive = true, RequiresApproval = true)]
    public Task<string> KubectlRestartAsync(
        [Description("Deployment name.")] string deployment,
        [Description("Namespace.")] string namespaceName,
        [Injected] IK8sClient client,
        CancellationToken cancellationToken = default) => ...;
}

var resources = new RuntimeResources(services);
var tools = AgentTools.FromObject(new K8sTools(k8s), resources);
var reply = await AgentChat.AskAsync(
    chatClient, "pods are crashlooping in production",
    tools: tools.Select(tool => (AITool)tool.Function));
```

- `[Tool]` (метод, `Name`, `Description`, `Group`, `Tags`, `Destructive`,
  `RequiresApproval`) — метаданные инструмента; `[Description]` на параметрах
  попадает в JSON-схему; `CancellationToken` обрабатывается `AIFunctionFactory`.
- `[Injected]`-параметр исключается из схемы модели и резолвится из
  `RuntimeResources` при вызове (ошибка — `MissingResourceException`).
  Альтернатива и рекомендация — внедрять клиента в конструктор класса
  инструментов (`K8sTools(IK8sClient k8s)`).
- `AgentTools.FromObject(target, resources)` сканирует публичные методы,
  проверяет уникальность имён и возвращает `AgentTool` (`Name`, `Description`,
  `Function`, `Group`, `Tags`, `Destructive`, `RequiresApproval`). Готовый
  пример — `examples/Reactifact.DevOps/K8sTools.cs`.
- `Destructive`/`RequiresApproval` пока только метаданные для будущего
  policy/approval-слоя и каталога: `FunctionInvokingChatClient` их не
  применяет автоматически.

### ToolCatalog, approval-gate и трассировка tool-вызовов

```csharp
var catalog = ToolCatalog.FromObject(
    new K8sTools(k8s),
    resources: new RuntimeResources(services),
    approval: new DelegateToolApprovalPolicy((tool, args) =>
        !tool.RequiresApproval || ConfirmInUi(tool, args)));

catalog.Groups;                                   // ["k8s", "k8s-mutating"]
catalog.Search("pods", includeDestructive: false); // поиск по name/description/group/tags
catalog.ToAITools(["kubectl_get"]);               // что отдать модели в ChatOptions.Tools
await catalog.InvokeAsync("kubectl_get", new Dictionary<string, object?> { ["namespaceName"] = "prod" });

// Прямой вызов destructive-инструмента проходит approval-политику:
// false -> ToolApprovalDeniedException, инструмент не выполняется.
// В чат-цикле то же самое включается через FunctionInvokingChatClient.FunctionInvoker:
var chat = chatClient.WithTools(approvalPolicy, tools, maxIterations: 8);
```

- `ToolCatalog` индексирует `AgentTool` по имени (дубли запрещены), умеет
  фильтровать по `query`/`group`/`tag`/`includeDestructive`, отдавать
  `Groups`, `Find`, `ToAITools` и вызывать инструмент по имени.
- `IToolApprovalPolicy` консультируется только для инструментов с
  `RequiresApproval` или `Destructive`; при отказе бросается
  `ToolApprovalDeniedException`, сам инструмент не вызывается. В
  `AgentChat.WithTools(policy, tools)` проверка встроена в
  `FunctionInvoker`; внутри `ToolCatalog.InvokeAsync` — тот же gate.
- Каждый вызов инструмента (через `AgentTool.InvokeAsync`,
  `ToolCatalog.InvokeAsync` или approval-обёртку) создаёт активность
  `reactifact.tool` в `ReactifactTelemetry.Source` с тегами имени, группы,
  `destructive`, `requires_approval`, `succeeded` и error-статусом при сбое.
- Если инструмент вызван внутри трассируемого узла (`Traces = true`,
  `RunResult.Trace != null`), вызов попадает в `RunTrace.ToolCalls` как
  `ToolCallSpan` (`Sequence`, `Name`, `Group`, `Destructive`,
  `RequiresApproval`, `Succeeded`, `Error`, `DurationMs`). Контекст трассы
  передаётся через `AsyncLocal`, поэтому параллельные запуски не смешиваются,
  а вызовы вне трассируемого узла просто ничего не пишут в trace.
- LLM-вызовы трассируются, если клиент обёрнут `client.WithTracing()`
  (`TracingChatClient`): внутри трассируемого узла каждый вызов пишется в
  `RunTrace.LlmCalls` (`Model`, `PromptTokens`, `CompletionTokens`,
  `Succeeded`, `Error`, `DurationMs`) и создаёт активность `reactifact.llm`.
  Стриминговый вызов записывается один раз после завершения/ошибки
  перечисления; токены у стрима не собираются (берутся из `ChatResponse.Usage`).

```csharp
var chat = chatClient.WithTracing();               // или new TracingChatClient(inner)
resources.Register<IChatClient>(chat);
var result = await tracedApp.RunAsync(seed);
foreach (var call in result.Trace!.LlmCalls)
    Console.WriteLine($"{call.Model} {call.PromptTokens}->{call.CompletionTokens} {call.DurationMs:F1}ms");
```
### UI, HTTP-чат и провайдеры

```csharp
// ASP.NET Core: Python-паритетные /traces + /contracts, API и чат в одном приложении
app.MapReactifact(reactifactApp, options => options.TraceStore = new InMemoryTraceStore());
app.MapReactifactChat(reactifactApp, new ReactifactChatOptions
{
    Store = new InMemorySessionStore(), // или SqliteSessionStore/FileSessionStore
    SeedFactory = message => new UserRequest(message),
    ReplyFactory = result => result.Context.Latest<FinalReply>()?.Data.ToString() ?? "",
    PendingAnswerFactory = (message, answerTypeId) => /* типизированный ответ для HITL */ null,
});
// GET /traces — Python-паритетный дашборд трейсов (сессии/HITL/compare/artifacts), GET /ui редиректит сюда,
// без внешних CDN; POST /chat {sessionId,message} → {reply,waiting,pendingQuestion,hash,outcome};
// GET /chat/history/{sessionId} → активные артефакты сессии.
```

- **Провайдеры.** В `Reactifact.AI` на собственном `ILLMProvider`:
  `OpenAICompatibleLLMProvider` (`/chat/completions`: OpenAI, DeepSeek, Groq,
  Mistral, Together, локальные серверы; tools + streaming SSE + usage),
  `AnthropicLLMProvider` (`/v1/messages`: tool use + streaming SSE),
  `GeminiLLMProvider` (`generateContent`/`streamGenerateContent`: function
  calling + usage), `OllamaLLMProvider` (`/api/chat`: NDJSON streaming + tools).
  Ошибки HTTP приходят как `LLMProviderException` (`StatusCode`, `Retryable`,
  `ResponseBody`). Регистрация: `resources.Register<ILLMProvider>(provider)`.
  Legacy `OpenAICompatibleChatClient` (текстовый `IChatClient`) остался в
  `Reactifact.AI.Microsoft`.

```csharp
var provider = new OpenAICompatibleLLMProvider(
    http, "deepseek-chat", "https://api.deepseek.com/v1", apiKey);
var agent = flow.AddToolAgent("ops", prompt, LLMTools.FromObject(new K8sTools(k8s)),
    goal: p => p.Text, options: new ToolAgentOptions { Provider = provider });
```

```csharp
// Стриминг на своём слое (один и тот же интерфейс у всех провайдеров):
await foreach (var ev in provider.StreamAsync(new LLMRequest
{
    Messages = [LLMMessage.User("hello")],
    SystemPrompt = "be brief",
}))
{
    if (ev.Text is { } text) Console.Write(text);
    if (ev.ToolCall is { } call) Console.WriteLine($"tool {call.Name}({call.ArgumentsJson})");
    if (ev.Completed) Console.WriteLine($" usage={ev.Usage?.PromptTokens}->{ev.Usage?.CompletionTokens}");
}
```
- **HTTP-чат.** `MapReactifactChat` хранит `Context` сессии в `ISessionStore`:
  новая реплика создаёт seed через `SeedFactory`, при `PendingQuestion` —
  отвечает через `PendingAnswerFactory(message, answerTypeId)` и продолжает
  тот же flow; ответ содержит `reply`, `waiting`, `pendingQuestion`, `hash`,
  `outcome`. История — активные артефакты сессии.

### Собственный AI-слой: `ILLMProvider`, `LLMTool`, `ToolLoop`

В `Reactifact.AI` свой фреймворк-независимый слой (без `Microsoft.Extensions.AI`):

```csharp
var provider = new FakeLLMProvider();
provider.Enqueue(LLMResponse.WithToolCalls(
    [new LLMToolCall("c1", "restart", "{\"deployment\":\"api\"}")], model: "fake"));
provider.Enqueue(LLMResponse.Text("restarted ok", "fake"));

var restart = new LLMTool
{
    Name = "restart",
    Description = "Restart a deployment.",
    ParametersSchema = "...",
    Destructive = true,
    RequiresApproval = true,
    Handler = (argsJson, ctx, ct) => ValueTask.FromResult<object?>("restarted"),
};
var gate = new DelegateToolApprovalGate((tool, call) => ToolApprovalOutcome.Pending);

var paused = await ToolLoop.RunAsync(
    provider, [LLMMessage.User("restart api")], [restart], approvalGate: gate);
// paused.Status == WaitingForApproval, paused.PendingCall == c1, инструмент не вызван

var done = await ToolLoop.ResumeAsync(
    provider, [restart], paused.State, ToolApprovalOutcome.Approved);
// done.Status == Completed, done.FinalText == "restarted ok"
```

- Свои контракты: `ILLMProvider` (`CompleteAsync`/`StreamAsync`), `LLMRequest`,
  `LLMResponse` (`Text`/`WithToolCalls`), `LLMMessage` (`System/User/Assistant/
  ToolResult`), `LLMToolCall`, `LLMUsage`, `LLMStreamEvent`, `LLMTool`
  (`Name/Description/ParametersSchema/Destructive/RequiresApproval/Group/Tags/
  Handler`), `FakeLLMProvider`.
- `ToolLoop` сам гоняет цикл model → tools → model: лимиты `MaxIterations`/
  `MaxToolCalls`, tool-ошибки возвращаются модели как `error: ...`, неизвестный
  инструмент — тоже. Каждый LLM- и tool-вызов пишет `RunTrace.LlmCalls` /
  `RunTrace.ToolCalls` и активности `reactifact.llm` / `reactifact.tool`.
- **HITL-пауза:** инструмент с `RequiresApproval`/`Destructive` без approval
  возвращает `WaitingForApproval` с `ToolLoopState` (`Messages`, `PendingCall`,
  `PendingRemaining`, `Iterations`, `ToolCallsExecuted`); `ResumeAsync(...,
  Approved|Denied|Pending)` продолжает с того же места. `Denied` не вызывает
  инструмент и отдаёт модели `approval denied`; `Pending` оставляет паузу.
- **Свои инструменты и обвязка.** `LLMTools.FromObject` находит
  `[Tool]`-методы и строит JSON-схему из параметров (исключая `[Injected]`);
  `LLMTools.Function(delegate)` оборачивает делегат; `LLMToolCatalog` умеет
  `Search/Groups/Find/Select/InvokeAsync` с `IToolApprovalGate` и пишет
  `RunTrace.ToolCalls`; `TracingLLMProvider`/`WithTracing()` добавляет
  `RunTrace.LlmCalls` и активность `reactifact.llm` (в `ToolLoop` не
  дублируется); `LLMChat.AskAsync(provider, prompt, tools?, instructions?)` —
  простой текстовый вызов.
- **Провайдеры.** `OpenAICompatibleLLMProvider`, `AnthropicLLMProvider`,
  `GeminiLLMProvider`, `OllamaLLMProvider` — свои адаптеры с текстом,
  tool-calling, streaming, usage и `LLMProviderException`; собранных
  риелторских ретраев/таймаутов на уровне провайдера пока нет.
- **Legacy-мост.** Старые `AgentTool`/`ToolCatalog`/`AgentChat`/
  `TracingChatClient`/`FakeChatClient`/`ReplayChatClient`/
  `OpenAICompatibleChatClient` перенесены в опциональный пакет
  `Reactifact.AI.Microsoft` (namespace `Reactifact.AI`, зависимость
  `Microsoft.Extensions.AI` только там). Основной `Reactifact.AI` от
  `Microsoft.Extensions.AI` не зависит; `ToolAgent`-рецепт и `ToolLoop`
  работают на собственном слое.

### Flow-рецепт tool-агента и HITL-approval через чат

```csharp
var flow = new Flow("ops-agent");
var prompt = flow.Input<Prompt>();
var agent = flow.AddToolAgent(
    "ops", prompt, [restartTool],
    goal: value => value.Text,
    options: new ToolAgentOptions
    {
        Provider = provider,          // или зарегистрируйте ILLMProvider в RuntimeResources
        SystemPrompt = "Use tools carefully.",
        Hitl = true,                  // approval-пауза через PendingQuestion
    });
var final = flow.Node<Final>("finish",
    ctx => new Final(ctx.Value<ToolAgentReply>("reply").Text),
    Inputs.Of(("reply", agent)));
flow.Output(final);
```

- `AddToolAgent` монтирует узел `{name}:tool`, который гоняет `ToolLoop` и
  отдаёт `ToolAgentReply(Status, Text, Messages, Iterations, ToolCallsExecuted)`.
  Цель (`goal`) превращает входной артефакт в первое user-сообщение.
- **HITL-пауза.** Если инструмент `RequiresApproval`/`Destructive`, узел
  сохраняет `ToolLoopState` в `PendingQuestion.Notes["toolLoopState"]` и
  возвращает `None`; поток останавливается с pending-вопросом
  (`QuestionKind.Approval`, answer type `ToolApprovalAnswer`). В `MapReactifactChat`
  `PendingAnswerFactory` создаёт `new ToolApprovalAnswer(message.Contains("yes"))`;
  на следующем запуске bridge создаёт answer-артефакт, узел просыпается,
  вызывает `ToolLoop.ResumeAsync` и продолжает с того же места (или задаёт
  следующий approval-вопрос). Отказ отдаёт модели `approval denied` без вызова
  инструмента. `Hitl = false` по умолчанию запрещает approval-инструменты без
  вопроса (или используйте свой `ApprovalGate`).
- **`Flow.Watch<T>(name?)`** — не-input trigger-порт на created/updated
  артефакты типа `T` (аналог Python `flow.watch`), используется рецептом для
  пробуждения по answer-артефакту. Состояние цикла сериализуется в notes,
  поэтому пауза переживает snapshot/SQLite-сессию.

### Примеры веб-чатов: `Reactifact.Support` и `Reactifact.DevOps`

```bash
dotnet run --project examples/Reactifact.Support                 # CLI: 5 сценариев + approval
dotnet run --project examples/Reactifact.Support -- web         # http://127.0.0.1:5080
dotnet run --project examples/Reactifact.Support -- web --url=http://127.0.0.1:5099
dotnet run --project examples/Reactifact.DevOps -- web          # http://127.0.0.1:5081
dotnet run --project examples/Reactifact.DevOps -- web --url=http://127.0.0.1:5098
```

- **DevOps web-чат.** `DevOpsServer.BuildWebApplication(...)` монтирует
  `MapReactifactChat` (UI использует `POST /api/chat/stream` и показывает
  `⏳/🧠/🔧`-статусы агента и approval-карточку Approve/Deny),
  новые `/traces`, `/traces/{id}`, `/sessions`, `/hitl`, `/api/ui/*`, `/contracts/mermaid` и `/health`;
  UI (`devops-web/index.html`) показывает домен, summary, evidence и ссылку на
  traces. Без настроенного провайдера работает детерминированный
  `devops-assistant` flow (route → specialist → AnyOf → reply). Скопируйте
  Python `.env` в `examples/Reactifact.DevOps/.env` (или задайте
  `Reactifact:AI` в `appsettings.json`) — и пример поднимет
  `BuildAgentApplication`: модель выбирает `kubectl_get`/`gitlab_pipeline`/
  `ansible_last_failure`, а destructive `kubectl_restart` идёт через
  approval-вопрос (`yes`/`no` в чате).

- **Домен.** `Question → lookup-order (@tool fetch_order через `LLMToolCatalog`) +
  retrieve-policy → Join(order, policy) → decide (детерминированная арифметика
  возврата) → reply` или `PendingQuestion(Approval)` → `ApprovalDecision` →
  `finalize`. Сумма и порядок id считаются кодом; LLM (если передан) может
  только перефразировать ответ и обязан сохранить order id и точную сумму.
- **Сценарии.** `ORD-1042` — авто-возврат `$89.00`; `ORD-2087` — `$349.00`
  и менеджерский approval (`yes, approve it` / `no, decline it`); `ORD-3301` —
  вне 30-дневного окна; `ORD-4410` — `in transit`; `ORD-9999` — not found;
  сообщение без id — просьба указать `ORD-…`. Approval-ответ парсится
  `SupportChat.PendingAnswer`, пауза и resume идут через
  `MapReactifactChat` + `ISessionStore`.
- **Веб.** `SupportServer.BuildWebApplication(...)` монтирует чат-страницу
  (`web/index.html`, тёмный UI с кнопками-примерами, spinner-статусами
  `Looking up the order…`/`Searching the refund policy…`/`Waiting for manager
  approval…`, approval-карточкой и decision context), `POST /chat/stream`
  (SSE status/message), `POST /chat`, `GET /chat/history/{sid}`, новые `/traces`/`/sessions`/`/hitl` (новый
  timeline-дашборд traces + contracts), `/traces`, `/contracts/mermaid` и
  `/health`. `DataFactory` возвращает UI-проекцию состояния (`messages`,
  `last`, `waiting`) в `ChatReply.Data`.
- **Тесты.** `SupportExampleTests` покрывают все 5 сценариев, approval/denial,
  опциональный LLM (перефразирование и откат при потере фактов), парсер
  ответа и end-to-end веб-чат (`/`, `/chat`, `/chat/history`, `/traces`,
  `/ui`, `/health`).

### `[Node]`-методы с авто-инъекцией

```csharp
[Node]
private static async Task<NodeOutput<Answer>> Reply(
    Decision decision,
    Order order,
    Progress progress,
    Human<Answer> human,
    Outbox outbox,
    ILLMProvider? llm = null,
    CancellationToken cancellationToken = default)
{
    progress.Report("Composing the reply…");
    if (decision.NeedsApproval)
        return human.Ask<ApprovalDecision>("Approve refund?", QuestionKind.Approval);

    outbox.Enqueue(new NotifyCustomer(decision.OrderId), $"notify:{decision.OrderId}");
    return new Answer("approved");
}

// Имя узла задаётся при сборке; без него берётся имя метода.
var reply = flow.Node<Answer>("reply", Reply, Inputs.Of(
    ("decision", decision), ("order", order), ("policy", policy)));
```

- **Входы** подставляются по имени параметра (без учёта регистра) из `Inputs.Of(...)`; `Artifact<T>` даёт handle, `T` — payload; `IReadOnlyList<Artifact<T>>`/`IReadOnlyList<T>` — many-входы. `[FromInput("key")]` задаёт ключ явно, `[FromService]` принудительно берёт сервис.
- **Сущности:** `Progress` (`.Report`), `IProgress<string>`, `Human<TOut>` (`.Ask<TAnswer>`), `Outbox` (`.Enqueue(...)`), `NodeContext`/`NodeContext<TOut>`, `IReadOnlyContext`, `RuntimeResources`, `ArtifactEvent`, `CancellationToken`, а также любые сервисы из `RuntimeResources`; optional-параметр с дефолтом/`?` получает `null`/дефолт.
- **Возврат:** `T`, `T?` (`null` → `NodeOutput<T>.None`), `NodeOutput<T>`, `Task<T>`, `Task<T?>` (в т.ч. `Task<int?>`), `ValueTask<T>`, `Task<NodeOutput<T>>`, `ValueTask<NodeOutput<T>>`, `void`/`Task`/`ValueTask` (как `None`). Ненулевой `T` автоматически заворачивается в `NodeOutput.Create`.
```csharp
[Node]
private static async Task<Answer?> Reply(
    Decision decision, Human<Answer> human, Outbox outbox, Progress progress)
{
    if (decision.NeedsApproval)
    {
        human.Ask<ApprovalDecision>("Approve refund?", QuestionKind.Approval);
        return null; // → NodeOutput<Answer>.None; доп. payload не нужен
    }
    outbox.Enqueue(new NotifyCustomer(decision.OrderId), $"notify:{decision.OrderId}");
    return new Answer("approved"); // → NodeOutput<Answer>.Create
}
```

`null` в `T?`/`Task<T?>`/`ValueTask<T?>` трактуется биндером как `NodeOutput<T>.None`; `Human<T>.Ask` можно вызывать как effect, не возвращая его результат.

- **Два способа:** тот же `flow.Node` принимает либо `NodeContext<TOut>`-метод/лямбду, либо bindable-метод; `[Node]` — необязательный маркер без аргументов.
- **Каноничный путь в примерах — `[Node]` + инъекция параметров.** Обычный узел
  возвращает сам payload (`Task<Answer>`, `Answer`, nullable `Answer?` → `None`),
  без `NodeOutput<T>`. Для создания с явным id/связями есть `Linked<T>`
  (`new Linked<Doc>(doc, id, new ProvenanceLink(...))`), для обновления —
  `Updated<T>` (`new Updated<Turn>(id, turn with { ... })`); обновление можно
  делать и через `changes.Update(...)`. `NodeOutput<T>` остаётся для
  `Deleted`/`Human`/`Outbox` и низкоуровневых случаев. Для нескольких
  артефактов/связей используйте инъектируемый `Changes` (`changes.Create(...)`,
  `changes.Link(...)`, `changes.Update(...)`) — это высокоуровневый аналог
  `Progress` для слота эффектов; низкоуровневый `ctx.Effects` в примерах не
  используется. `Changes`, `Linked<T>` и `Updated<T>` поддерживаются и
  reflection-binder'ом, и source generator'ом.

- **Source generator `Reactifact.Generators`:** для `[Node]`-методов с доступными типами сигнатуры генерирует типизированный delegate и binder (без reflection-вызова на каждом запуске), регистрирует через module initializer в `NodeMethodRegistry`, проверяет `[FromInput]` на наличие binding при регистрации. Недержимые/недоступные сигнатуры (private nested types, generic methods, void-only и т.п.) автоматически падают обратно на reflection-биндер; `[Tool]`-генератор — следующий шаг.
- **Пример:** `DevOpsFlow` route-узел уже использует `[Node]`-метод `RouteStep(UserRequest request, Progress progress)`.

### Эргономика шага: `NodeContext<TOut>` и `ctx.Ask/Outbox/Create/Link`

`flow.Node<TOut>` передаёт в лямбду/метод типизированный `NodeContext<TOut>`; можно указывать method group напрямую:

```csharp
private static async Task<NodeOutput<Reply>> ReplyStep(NodeContext<Reply> ctx)
{
    var decision = ctx.Get<Decision>("decision");
    ctx.Progress("Composing the reply…");
    if (decision.Data.NeedsApproval)
        return ctx.Ask<ApprovalDecision>("Approve refund?", QuestionKind.Approval,
            notes: new Dictionary<string, object?> { ["order_id"] = decision.Data.OrderId });

    ctx.Outbox(new NotifyCustomer(decision.Data.OrderId), $"notify:{decision.Data.OrderId}");
    var created = ctx.Create(new Reply { ... }, $"reply:{decision.Id}");
    ctx.Link(created.Id, Relations.SupportedBy, decision.Id);
    return ctx.None; // или return new Reply { ... }
}

var reply = flow.Node<Reply>("reply", ReplyStep, Inputs.Of(("decision", decision)));
```

- `Ask<TAnswer>` независим от `TOut` — узел возвращает `Reply`, а ответ ждёт `ApprovalDecision`;
- `Outbox` — отдельный эффект, поэтому в одном шаге можно и ответить, и поставить outbox-intent;
- `Create/Update/Delete/Link/Unlink` — обёртки над `ctx.Effects`, `Output`/`None` — typed-результаты;
- artifact-записи узла по-прежнему должны иметь объявленный тип `TOut` (кроме специальных `PendingQuestion`/`PendingAction`/`Deletion`).

### Chat engine и канонический web-контракт

```csharp
var chat = new Chat(app, new ChatConfig
{
    Store = new InMemorySessionStore(),
    SeedFactory = (message, sessionId) => new UserMessage(message),
    PendingAnswerFactory = (message, answerTypeId) =>
        answerTypeId == ArtifactTypes.IdOf(typeof(ApprovalAnswer)) ? new ApprovalAnswer(message) : null,
    ReplyFactory = result => result.Context.Latest<Reply>()?.Data.Text ?? "",
    DataFactory = result => SupportChat.State(result),
});

var turn = await chat.InvokeAsync("refund ORD-1042 please", sessionId: "s1");
await foreach (var ev in chat.StreamAsync("yes, approve it", "s1"))
{
    // Session → Status/Tool… → Message(ChatTurnResult)
}
var state = await chat.HistoryAsync("s1");
await chat.DeleteSessionAsync("s1");

// Bounded conversation memory: keep last N message artifacts, optionally summarize pruned ones.
var memory = new ChatMemory
{
    MessageTypes = [typeof(UserMessage), typeof(Reply)],
    Keep = 4,
    DigestId = "digest",
    Summarize = async (resources, previousDigest, stale, ct) => previousDigest + "\n" + string.Join("\n", stale.Select(a => a.Data)),
};
var transcript = ChatTranscript.FromContext(context, typeof(UserMessage)); // messages + waiting question
```

- `Chat` — единый core-движок поверх `Application` + `ISessionStore`; хранит контекст между ходами, возобновляет `PendingQuestion` через `PendingAnswerFactory`, сохраняет сессию после запуска, эмитит `ChatEvent` (`Session`/`Status`/`Tool`/`Message`), при ошибке запуска отдаёт fallback-сообщение (`FallbackReply`, `Data["error"]`).
- На одну `sessionId` берётся `SemaphoreSlim` — конкурентные запросы к одной сессии сериализуются, разные сессии не блокируют друг друга.
- HTTP-адаптер `MapReactifactChat` теперь использует этот движок:
  - canonical `POST /api/chat/stream` (`{message, session_id?}`) → SSE `event: session` `{session_id}`, `event: status|tool` `{message, source_kind, data?}`, `event: message` (`ChatTurnResult`), `event: error` `{error:{code,message}, message}`;
  - `POST /api/chat` — тот же turn без SSE; `GET/DELETE /api/runs/{sessionId}` (и `/runs/{sessionId}`) — состояние сессии и удаление;
  - legacy `POST /chat`, `POST /chat/stream`, `GET /chat/history/{sessionId}` сохранены для совместимости (UI примеров уже ходят в `/api/chat/stream` и `/api/runs/{sessionId}`).
- Default history отдаёт `messages` (`user`/`assistant` по seed/остальным текстовым артефактам, включая pending-вопрос с `waiting:true`), `artifacts` (id/type/version/sha256/data), `waiting`, `pendingQuestion`, `hash`; `HistoryFactory` может дать свою проекцию. `ChatTranscript.FromContext(...)` строит типизированный transcript (`ChatTranscriptMessage`) и `ToState()`.
- `ChatMemory` (аналог Python): после turn-а оставляет последние `Keep` артефактов из `MessageTypes`, удаляет старые патчем автора `chat-memory`; при `Summarize` передаёт `(resources, previousDigestText, staleArtifacts)` и сохраняет rolling digest (`DigestId`, по умолчанию `ChatDigest`, либо `BuildSummary(text)`).

### Recipes: PromptTemplate, StructuredLLM, AddLLMStep, ApprovalInterpreter

```csharp
var template = PromptTemplate.Parse("Order {OrderId}: {Amount:0.00}");

var answer = await StructuredLLM.CompleteAsync<Answer>(
    provider,
    new LLMRequest
    {
        SystemPrompt = "You are a concise assistant.",
        Messages = [LLMMessage.User("Summarize the refund")],
    },
    instructions: "Return Answer JSON",
    maxAttempts: 2);

var step = flow.AddLLMStep<Question, Answer>(
    "answer",
    question,
    prompt: q => template.Render(q));
```

- `PromptTemplate`: `{name}`/`{name:format}`/`{{`/`}}`, рендер из словаря или публичных свойств объекта; отсутствующий placeholder → `KeyNotFoundException`.
- `StructuredLLM.CompleteAsync<T>`: добавляет в system prompt JSON-schema типа (через `LLMToolSchema`), просит только JSON, вырезает markdown-fence, парсит `JsonDefaults.Options`, ретраит до `maxAttempts`, бросает `LLMStructuredOutputException` с `RawText`; вызовы идут через `WithTracing()` и попадают в `RunTrace.LlmCalls`.
- `AddLLMStep<TInput,TOut>`: монтирует узел Flow с `Progress("Calling LLM for …", Agent)`, берёт `ILLMProvider` из `RuntimeResources`, рендерит prompt (func/шаблон) и возвращает typed `TOut`; опции `LLMStepOptions` (`Prompt`, `SystemPrompt`, `Model`, `Temperature`, `MaxOutputTokens`, `Instructions`, `MaxAttempts`, `Priority`).
- `ApprovalInterpreter.Interpret(message, policy?)` → `ApprovalInterpretation(Approved?, Reason, PolicyHash)`: детерминированно распознаёт yes/approve/ok и no/deny/reject (в том числе русские формы), для неоднозначных возвращает `Approved = null`/`NeedsClarification`; `PolicyHash` стабилен для описания политики.

### Progress из доменных функций (`IProgress<string>`)

Доменная функция может не знать про Reactifact и всё равно сообщать несколько статусов через стандартный .NET `IProgress<string>`:

```csharp
public static async ValueTask<Report> InvestigateAsync(
    Problem problem, IClient client, CancellationToken ct, IProgress<string>? progress = null)
{
    progress?.Report($"Connecting to {problem.Target}…");
    progress?.Report("Reading resources…");
    var data = await client.ReadAsync(problem.Target, ct);
    progress?.Report("Analyzing results…");
    return new Report(data);
}

// Узел Flow просто передаёт адаптер:
var report = await DevOpsDomain.InvestigateAsync(
    ctx.Value<Problem>("problem"), client, ctx.CancellationToken,
    ctx.AsProgress(ProgressKind.Agent));
```

- `ctx.AsProgress(ProgressKind.Agent)` возвращает `IProgress<string>`, каждый `Report(msg)` превращается в `ProgressEvent` с узлом, generation и `data`.
- `DevOpsDomain.InvestigateK8sAsync/InvestigateGitLabAsync/InvestigateAnsibleAsync` уже работают по этому паттерну и публикуют по 3 шага (`Connecting…`, `Listing/Reading…`, `Analyzing/Summarizing…`); в `/chat/stream` они приходят как `event: status` с `"kind":"agent"`.
- Если нужен другой ambient-канал, можно так же прокинуть свой `IProgress<T>`/callback-интерфейс; `Progress<T>` .NET не требуется — адаптер синхронный и не зависит от SynchronizationContext.

### Конфигурация AI: `LLMSpec`, `EmbeddingSpec`, `.env` и `appsettings.json`

```csharp
// 1. Явная декларативная спека (как Python LLMSpec)
var spec = new LLMSpec
{
    Provider = "openrouter",
    Model = "deepseek/deepseek-v4-flash",
    ApiKeyEnv = "OPENROUTER_API_KEY",
    MaxTokens = 2048,
    RetryAttempts = 3,
    RetryBackoff = TimeSpan.FromSeconds(0.5),
    ExtraBody = new Dictionary<string, object?> { ["reasoning"] = new Dictionary<string, object?> { ["enabled"] = false } },
};
var llm = spec.Build(onError: e => Console.WriteLine($"LLM unavailable: {e.Reason}")); // null → fallback
var required = spec.BuildRequired(); // ProviderConfigException(Reason=...)
var description = spec.Describe();   // без секретов: provider/model/baseUrl/configured/hasApiKey...

// 2. Из prefixed env (REACTIFACT_LLM_*) или из удобных OPENROUTER_*/OPENAI_*/AI_*
var fromPrefixed = LLMSpec.FromEnvironment();
var auto = LLMSpec.DetectEnvironment(); // OPENROUTER_* → OPENAI_* → AI_*

// 3. .env рядом с примером/проектом (не перезаписывает реальные env)
DotEnv.Load();
// 4. appsettings.json: секция "Reactifact:AI" в примерах маппится в LLMSpec.FromMapping(...)

// Эмбеддинги — тот же паттерн:
var embedder = new EmbeddingSpec { Provider = "openai", Model = "text-embedding-3-small", ApiKeyEnv = "OPENAI_API_KEY" }
    .Build();
var vectors = await embedder!.EmbedAsync(new EmbeddingRequest { Inputs = ["hello", "world"] });
```

- **`LLMSpec` / `EmbeddingSpec`** повторяют Python-удобство: одно значение →
  провайдер или `null` с причиной (`missing_key`, `missing_base_url`,
  `unknown_provider`, `build_error`), `BuildRequired` с
  `ProviderConfigException`, `Describe()` без ключей, `FromMapping` с алиасами
  (`model_name`, `api_token`, `timeout_seconds`), `FromEnvironment` с префиксом
  (`REACTIFACT_LLM_`/`REACTIFACT_EMBEDDING_`), `DetectEnvironment`.
  Поддержаны провайдеры `openai`, `openrouter`, `deepseek`, `groq`, `mistral`,
  `together`, `fireworks`, `cerebras`, `qwen`, `nvidia`, `perplexity`, `xai`,
  `zai`, `github-models`, `anthropic`, `gemini`, `ollama` и совместимые
  алиасы (`compatible`/`custom`/`local`/`vllm`/`lmstudio`).
- **Resilience:** `timeout`, `retry_attempts`, `retry_backoff` (экспоненциальный
  backoff для retryable `429/5xx`/сетевых ошибок) и `min_interval` (pacing)
  реально применяются через `ResilientLLMProvider`; `ExtraBody`,
  `ExtraHeaders`, `AuthHeader/AuthScheme/RawKey`, `AllowAnonymous`,
  `Temperature`/`MaxTokens` тоже подключены.
- **`DotEnv`:** без NuGet, поддерживает комментарии/кавычки/`export`, ищет
  `.env` вверх от cwd и каталога приложения, по умолчанию не перезаписывает
  существующие env. `.env.example` лежит в `examples/Reactifact.Support` и
  `examples/Reactifact.DevOps`.
- **`appsettings.json`:** `Reactifact.Support`/`Reactifact.DevOps` читают
  секцию `Reactifact:AI` (см. `appsettings.example.json`) и строят `LLMSpec`;
  приоритет: env/`.env` → `appsettings.json` → дефолты провайдера.
- **DevOps-агент:** если OpenRouter/OpenAI/`Reactifact:AI` настроены,
  `examples/Reactifact.DevOps` запускает `DevOpsFlow.BuildAgentApplication`:
  `AddToolAgent` с инструментами k8s/GitLab/Ansible, `kubectl_restart`
  (destructive) останавливает Flow через `PendingQuestion`, а `yes`/`no` в
  веб-чате возобновляют цикл. Без ключей остаётся прежний детерминированный
  routing-fallback.

### Логи (`Reactifact.Logging`)

Коррелированные структурированные логи: `run_id`, `session_id`, `generation`,
`agent`, `request_id` автоматически добавляются runtime/агентами через
`LogContext` (AsyncLocal) и попадают в human/JSON-формат. Библиотека по
умолчанию молчит; приложение включает логи одной строкой.

```csharp
using Reactifact.Logging;

// Консольный вариант: human в stderr/stdout, env-оверрайды работают сразу.
using var logging = ReactifactLogging.Configure();

// JSON + файл с дневной ротацией:
using var jsonLogs = ReactifactLogging.Configure(options =>
{
    options.Format = "json";
    options.Level = Microsoft.Extensions.Logging.LogLevel.Debug;
    options.File = new LogFileOptions { Path = "logs/reactifact.log", Rolling = "day", RetainDays = 7 };
});
```

ASP.NET Core / `ILoggingBuilder`:

```csharp
builder.Logging.ClearProviders();
builder.Logging.AddReactifactLogging(builder.Configuration);
```

```json
{
  "Reactifact": {
    "Logging": {
      "Level": "Information",
      "Format": "human",
      "Console": true,
      "Categories": { "Reactifact.AI.ToolLoop": "Debug" },
      "File": { "Path": "logs/reactifact.log", "Rolling": "day", "RetainDays": 7 }
    }
  }
}
```

Env-оверрайды: `REACTIFACT_LOG_LEVEL` (fallback `LOG_LEVEL`),
`REACTIFACT_LOG_FORMAT=human|json` (fallback `LOG_FORMAT`),
`REACTIFACT_LOG_CONSOLE=0|1`, `REACTIFACT_LOG_FILE`,
`REACTIFACT_LOG_FILE_ROLLING=day|none`, `REACTIFACT_LOG_RETAIN_DAYS`.
`LogContext.Bind("tenant", "acme")` добавляет доменные поля в scope;
`RuntimeResources.LoggerFactory` / `ILoggerFactory` из DI имеют приоритет над
глобальным factory. Логи пишут метаданные (статусы, длительности, счётчики,
идентификаторы артефактов/инструментов), но не тексты промптов, artifact data
и аргументы tools. Покрыты runtime/node/guardrails/authz/outbox, `ToolLoop` и
`AddToolAgent` (HITL), `Reactifact.Knowledge` (ingest/query/http).

## Соответствие Python-версии

| Python | .NET |
| --- | --- |
| `class Question(BaseModel)` | `record Question(...)` / класс + `System.Text.Json` |
| `flow.input(Question)` | `flow.Input<Question>()` |
| `flow.node(fn, inputs={...})` | `flow.Node<TOut>("name", ctx => ..., Inputs.Of(...))` |
| `fn(question: Question) -> Answer` | `ctx.Value<Question>(question)` → `new Answer(...)` / `NodeOutput.Create(...)` |
| `port.created/.updated/.changed/.deleted` | `.Created()`, `.Updated()`, `.Changed()`, `.Deleted()` |
| `port.readonly()/where()/debounce()/subclasses()` | `.Readonly()`, `.Where(...)`, `.Debounce()`, `.Subclasses()` |
| `T \| None` вход | `port.Optional()` + `ctx.TryGet<T>(port)` |
| `list[Artifact[T]]` | `port.Many()` + `ctx.GetAll<T>(port)` |
| `Linked(value, links=(...))` | `NodeOutput.Create(value, id: ..., links: [new ProvenanceLink("relation", target)])` |
| `Updated[T]`, `Deleted[T]`, `Human[T]`, `Outbox[T]` | `NodeOutput.Updated<T>`, `.Deleted<T>`, `.Human<T>`, `.Outbox<T>(payload, idempotencyKey, kind?, id?)` |
| `None` из узла | `NodeOutput<T>.None` (типизированный no-op для объявленного выхода) |
| `effects.create(...)` | `ctx.Effects.Create(...)` |
| `flow.compile(config)` → `Application` | `flow.BuildApplication(config)` или `flow.Compile().CreateApplication(config)` |
| `@tool` | `[Tool]`-атрибут на методе + `LLMTools.FromObject(...)` (или `LLMTools.Function(delegate)`) + `LLMToolCatalog`/`ToolLoop`/`LLMChat.AskAsync` (`Reactifact.AI`; legacy `AgentTools` — в `Reactifact.AI.Microsoft`) |
| `Injected[T]`, `RuntimeResources` | `ctx.GetService<T>()` из `IServiceProvider` (`RunConfig.Services`, `Application.Override<T>`) |
| `Outbox[T]` | `NodeOutput.Outbox<T>(payload, idempotencyKey)` + `RunConfig.Dispatcher` |
| `ScenarioLab`, traces, sessions, CLI, HTTP, MCP | в дорожной карте |

### Отличия дизайна

- **Никакой интроспекции сигнатур.** В C# нет `Annotated[T, Unscoped()]` и
  `get_type_hints`, поэтому связывание явное, а метаданные — через типы и
  атрибуты. В планах — source generator для статической проверки и
  регистрации без рефлексии.
- **Дженерики вместо pydantic.** Валидация — явные проверки/валидаторы,
  сериализация — `System.Text.Json`. Полиморфные исходы — иерархии записей.
- **Детерминированные auto-id.** Если id не задан, он выводится из типа,
  триггера и канонического хеша payload — повторный запуск даёт те же id.
- **Type id по умолчанию — полное имя CLR-типа** (`Namespace.Type`), чтобы
  одноимённые вложенные типы не конфликтовали; для стабильности контрактов
  задавайте `[ArtifactType("...")]`. Разрешение id из персистентного состояния
  требует явной регистрации: `ArtifactTypes.Register<Answer>()`.
- **Хеши не совпадают побайтово с Python-версией**: другой профиль JSON и
  type id. Детерминизм гарантируется внутри .NET-рантайма; для
  кросс-языковой совместимости потребуется отдельный общий профиль.
- **Один писатель.** Исполнение узлов в генерации может идти параллельно
  (`MaxConcurrency`, синхронные узлы запускаются на thread pool), но коммиты
  применяются последовательно в порядке работы (приоритет + стабильная
  сортировка), поэтому итоговый хеш не зависит от того, какой узел завершился
  первым. При fail-loud ошибка одного узла отменяет соседей через связанный
  `CancellationToken` и оборачивается в `NodeExecutionException`.

## Структура репозитория

```text
src/Reactifact/
  Core/Artifacts/   IArtifact, Artifact, ArtifactVersion, ArtifactTypes, ошибки, фабрика
  Core/Context/     Context, IReadOnlyContext, ContextHashing
  Core/Events/      ArtifactEvent, EventType, Relation, Relations, ProvenanceStep
  Core/Patching/    Patch, операции, Commit, CommitOperation, AutoIds
  Core/Hashing/     JsonDefaults, CanonicalJson, Hashing
  Core/Models/      PendingQuestion, PendingAction, Deletion
  Flow/             Flow, FlowStage, Port, NodeHandle, Inputs, Compiled/*
  Flow/Contracts/   WiringReport, NodeWiring, BindingWiring, EdgeWiring, ...
  Logging/          LogContext, ReactifactLog (structured correlation + ILogger)
  Tracing/          RunTrace, GenerationTrace, NodeSpan, ITraceStore, InMemoryTraceStore
  Observability/    ReactifactTelemetry (ActivitySource), ProgressEvent, ProgressKind
  Runtime/          NodeContext, NodeOutput, Effects, Runtime, Application, RunConfig,
                    RuntimeResources, ResourceKey, ResourceScope, ResourceContext
  Persistence/      ContextSerializer, ContextSnapshot, ISessionStore,
                    InMemory/FileSessionStore, Replay, ReplayReport
  Testing/          ScenarioLab, Scenario, ScenarioResult,
                    ScenarioAssertionException, FaultingDispatchProxy
  Eval/             Metrics, MetricResult, JsonDifference, CitationScore,
                    EvalCase, EvalDataset, EvalRunner, EvalReport,
                    EvalCaseResult, EvalFailedException
src/Reactifact.Sqlite/      SqliteSessionStore, SqliteTraceStore (опциональный пакет)
src/Reactifact.Generators/  Roslyn source generator [Node]-биндеров
src/Reactifact.AI/          собственный AI-слой: ILLMProvider, ToolLoop, AddToolAgent, свои провайдеры
src/Reactifact.AI.Microsoft/ опциональный legacy-мост к Microsoft.Extensions.AI
src/Reactifact.AspNetCore/  MapReactifact, ReactifactApiOptions, Dashboard/Python templates + UI projection
src/Reactifact.Mcp/         MCP client (HTTP/SSE + stdio), tools/resources/prompts helpers
src/Reactifact.Masking/     prompt masking: detectors, codec/vault, MaskingLLM
src/Reactifact.Postgres/    PostgreSQL checkpoint, session and trace stores + durable tags
src/Reactifact.Logging/     console human/JSON formatters, rolling file sink, config/env binding
src/Reactifact.Knowledge/   knowledge pipeline: connectors/extractors/chunkers/embedders/indexes
src/Reactifact.Knowledge.Sqlite/ SQLite index, docstore, document archive
src/Reactifact.Cli/         CliApp, FlowLoader, команды run/contracts/traces
examples/Reactifact.Demo/   порт reactifact/demo.py
examples/Reactifact.DevOps/ доменные классы/функции + сборка Flow + DI (devops-стиль)
examples/Reactifact.Support/ порт support: refund-агент, approval, CLI и веб-чат UI
examples/Reactifact.Knowledge/ порт examples/knowledge: multi-source flow, evidence/claims, calculator, eval, CLI/web+SSE
examples/Reactifact.KnowledgeBase/ порт examples/knowledge_base: индексация и запросы к KB
tests/Reactifact.Tests/     326 тестов: Context, Flow, Runtime, качество, контракты,
                            трассы/tool-calls/LLM, наблюдаемость, композиция, Scope,
                            kinds, персистентность, SQLite, ресурсы/DI, outbox,
                            AI/[Tool]/каталог/approval/legacy-мост, собственный AI-слой/
                            ToolLoop/HITL/AddToolAgent+чат, свои tools/catalog/
                            tracing, OpenAI/Anthropic/Gemini/Ollama (mock HTTP),
                            support/devops-примеры + веб-чаты, LLMSpec/
                            EmbeddingSpec/DotEnv/resilience, DevOps LLM-agent+HITL,
                            Progress/SSE `/chat/stream`/UI, domain `IProgress<string>`,
                            `NodeContext<TOut>`/Ask/Outbox/method-group, `[Node]` binder
                            (nullable T?→None, source generator + reflection fallback),
                            Chat engine + canonical `/api/chat/stream`/`/api/runs`,
                            ChatMemory/ChatTranscript,
                            rich dashboard + Python templates, MCP client, deferred ToolCatalog,
                            outbox retry/typed payload, сценарии/golden,
                            eval, HTTP/UI/chat, CLI, DevOps-пример, replay,
                            guardrails/authz/memory, clarify-HITL, logging,
                            knowledge pipeline/SQLite, Sources/IndexSource/retrieval eval,
                            Changes/Linked/Updated/[Node] generator, Scope owner, Knowledge examples/web,
                            PublicApi.approved.txt, демо-паритет
docs/adr/0001-dotnet-port-core.md   архитектурное решение о порте
```

Один публичный тип — один файл. В проекте включены `Nullable`,
`TreatWarningsAsErrors`, `GenerateDocumentationFile` (CS1591 для публичного
API), встроенные анализаторы .NET и `.editorconfig`.

## Дорожная карта

1. **Recipes дальше**: conversation/turn hooks, `router`/`supervisor`,
   approval gate recipes поверх `ApprovalInterpreter`, `map_reduce`,
   `reflection`, `plan_execute`, `swarm`, `search`/`materialize_doc`, `skills`.
2. **Остальные примеры и адаптеры**: перенести оставшиеся Python-примеры
   (`repair`, `knowledge`, `knowledge_formats`, `forklab`, `workspaces`,
   `crew`, `code_review`, `fintech_audit`, `medic_lab`, `outbox`, `sandbox`,
   `masking`, `tour`, `repo_agent`, `starter_app`), deepen `devops` (clarify-HITL,
   memory, guardrails, online eval). Chat engine и canonical `/api/chat/stream` +
   `/api/runs/{sid}` уже сделаны.
3. **Knowledge pipeline**: connectors, extractors, chunkers, embedders,
   indexes, rerank, ingest/query, citations.
4. **AI-слой и адаптеры**: MCP-сервер/клиент, structured-output/JSON-schema,
   стриминговые helper'ы `ToolLoop`/`AddToolAgent`, media providers
   (image/speech/transcription/video), pricing/quota/token-бюджеты, векторный
   retrieval поверх `IEmbedder`, source generator для `[Tool]`, OpenAPI для HTTP.
5. **Наблюдаемость/eval дальше**: `Meter`/OpenTelemetry, retention/compaction
   трасс, OTLP/Langfuse/Postgres traces; загрузка датасетов из JSON,
   параллельный прогон, LLM-судьи и online eval.
6. **Подграфы/AOT**: вложенные `Flow` как узлы, `IsAotCompatible`.

## Известные ограничения v0.2

- При восстановлении снимка в новом процессе пользовательские типы нужно
  заранее зарегистрировать через `ArtifactTypes.Register<T>()`; JSON считается
  доверенным вводом (десериализуются только зарегистрированные типы).
- `Context.At(version)` не восстанавливает очередь событий и provenance-рёбра,
  добавленные напрямую через `Context.Link` в обход патчей.
- Трассы живут в памяти и в `ITraceStore` (`InMemoryTraceStore`, `SqliteTraceStore`);
  встроенного OTLP-экспортёра и retention-политик нет — активности отдаются
  через стандартный `ActivitySource`, экспорт подключает потребитель.
- Live-progress синхронный (`IProgress<ProgressEvent>`), без собственной
  очереди/буферизации; исключения sink-а подавляются.
- Метрик (`Meter`) пока нет.
- Kinds/Scope string-backed: сырая строка всё ещё компилируется (как в Python),
  поэтому опечатка в кастомном имени не ловится компилятором — используйте
  константы/enum-подобные значения. `Scope.ByKey` принимает `Func<object, object?>`
  (без типизированного селектора по типу триггера).
- `ResourcesFactory` создаёт ресурсы на `RunAsync`; `ResourceContext`
  заполняется приложением/адаптером (`WithResourceContext`), `Chat` теперь
  автоматически проставляет `SessionId` в сохраняемые трассы; `Request`/`Tick`
  заполняются вызывающим кодом.
  Встроенные поля Python (`llm`, `embedder`, `guardrails`, `quota` и т.д.) не
  выделены отдельными свойствами — любые такие зависимости регистрируются как
  typed-ресурсы (например, `Register<IChatClient>(...)`).
- CLI работает с уже собранной сборкой приложения (reflection-загрузка в
  `AssemblyLoadContext.Default`); интерактивного REPL/чата и MCP пока нет.
- Свои провайдеры (`OpenAICompatibleLLMProvider`/`AnthropicLLMProvider`/
  `GeminiLLMProvider`/`OllamaLLMProvider`) проверены на mock HTTP; live-тесты
  требуют ключей/серверов. `LLMSpec`/`EmbeddingSpec` дают retry/timeout/pacing
  и structured JSON fields, но proxy-настройки (`*_PROXY`) пока не подключены,
  structured output как отдельный контракт не выделен, а `EmbeddingSpec`
  работает только через OpenAI-совместимый `/embeddings` (без локальной
  retrieval-инфраструктуры). Схемы `LLMTools.FromObject` покрывают базовые
  типы, коллекции и вложенные объекты (без `oneOf`/`anyOf` и JSON Schema drafts).
  Legacy `OpenAICompatibleChatClient` в `Reactifact.AI.Microsoft` по-прежнему
  только текст. Chat engine (`Chat`/`ChatConfig`) уже ведёт сессии с
  per-session блокировкой, canonical SSE `/api/chat/stream` и `/api/runs/{sid}`,
  но пока нет полноценных `ChatMemory`/transcript/hooks, `POST /api/chat/clear`,
  heartbeat `: ping`; default history — эвристика по типам артефактов, для
  доменных приложений задаётся `HistoryFactory`.
- Python-версия ушла вперёд до 0.46: MCP-клиент и сервер, deferred tool groups/
  ToolCatalog search/invoke built-ins, retries/fallback/redaction, trace columns,
  prompt masking со SQLite-словарём, Postgres checkpoints/sessions (append-log
  compaction)/traces с durable tags, `maxTraces` retention и CLI
  `scenario --from-trace` уже портированы; нормализованные Postgres spans/HITL
  ledger, OAuth token storage и budget по tokens/cost в `ToolLoop` пока нет.
  В C#
  `ToolLoop` остаётся статическим API (вместо Python class-first) с typed
  событиями и теми же возможностями через `ToolLoopOptions`.
- HTML-дашборд `/traces`/`/sessions`/`/hitl`/`/contracts` повторяет Python-шаблоны
  визуально; теги/заметки трейсов и tombstone-удаления в этом milestone
  хранятся в памяти router-а (не персистятся в `SqliteTraceStore`), а
  `ContractReport` C#-ядра беднее Python (нет JSON-схем портов и описаний tools).
  Расширенные `NodeSpan`/`LlmCallSpan`/`ToolCallSpan` сохраняют данные
  best-effort с ограничением preview-данных артефактов до 4000 символов.
- HTTP-адаптер: `POST /run` и `/stream` засевают один артефакт (тип сида
  выводится, если у flow один тип входа, иначе задайте `SeedType`); нет
  аутентификации/авторизации/CORS/rate-limiting (это ответственность
  хост-приложения), нет OpenAPI-метаданных и возобновления SSE; тело запроса
  обязано быть JSON.
- Eval детерминированный: метрики без LLM-судей, `Text` не делает
  семантическое/нечёткое сравнение, `CitationScore` работает по множествам
  (дубликаты игнорируются), `JsonDiff` использует точечные пути без
  экранирования ключей с точками/скобками. `EvalRunner` прогоняет кейсы
  последовательно; загрузка датасетов из JSON — на стороне пользователя.
- `ScenarioLab`: `Fault<T>` работает только для интерфейсов (через
  `DispatchProxy`) и бросает исключение при каждом вызове; нет сценариев
  «сбой на N-м вызове» и параллельного запуска сценариев с общим окружением.
  Golden-снимок включает payload артефактов, поэтому изменения модели данных
  требуют обновления golden-файлов.
- `FileSessionStore`/`SqliteSessionStore` синхронные и рассчитаны на локальное
  использование; распределённой блокировки и exactly-once нет.
- Нет `flow.branch(...)` по union-веткам (`Case<U>` есть на порту, но
  ветвление-роутер не реализовано), подграфов и `Scope`-сессий между ходами.
- `Join` поддерживает 2–3 участника с явными селекторами ключа и требует
  привязать все порты группы; `AnyOf<T>` — один тип payload (для смешанных
  типов используйте `AnyOf(params Port[])` и `GetAny`).
- `Merge` сливает только активные артефакты и provenance; удаления (tombstone)
  и очередь событий второй ветки не переносятся.
- Сервисы в `NodeContext` резолвятся из корневого `IServiceProvider`, без
  отдельного scope на запуск; outbox-диспетчер вызывается последовательно;
  ретраи/бэкофф и `OnDispatchError` есть, но фонового воркера/очереди и
  спанов outbox в `RunTrace` пока нет.
- `ReplayChatClient` (legacy-мост `Reactifact.AI.Microsoft`) записывает только
  текст ответов (без tool-call'ов и usage). Собственный цикл вызовов
  инструментов делает `ToolLoop`/`AddToolAgent`; `FakeLLMProvider` умеет
  сценарные tool calls.
- Approval в собственном `ToolLoop` — это `IToolApprovalGate` с
  `Approved/Denied/Pending` и `ResumeAsync`; в Flow-рецепте `AddToolAgent`
  `Pending` превращается в `PendingQuestion`, который возобновляется из
  `MapReactifactChat`. Legacy `AgentChat.WithTools(policy, tools)` по-прежнему
  бросает `ToolApprovalDeniedException` синхронно (без паузы Flow).
  Tool- и LLM-спаны пишутся в `RunTrace`, если вызов произошёл внутри
  трассируемого узла (LLM — через `ToolLoop` или `WithTracing()`).
  `[Tool]`-методы не поддерживают generic-методы.
- Стадии: synthetic wake для `Turn`/`Context` и очередь событий; нет
  outbox-дренажа и отдельных tail-стадий.
- `Deleted`-порт отдаёт последний снимок удалённого артефакта; маркер
  `Deletion` пока не создаётся.
- При fail-loud исключение узла прерывает генерацию до любых коммитов;
  события, уже снятые из очереди на этой генерации, не возвращаются (как и в
  Python-версии).
- `ArtifactFactory` использует скомпилированное expression-дерево для
  создания `Artifact<T>` по runtime-типу — это быстрее рефлексии, но ещё не
  AOT/trimming-совместимо.
- Нет Python-совместимого профиля канонического JSON (см. выше).

## Тесты

```bash
dotnet test
```

Покрыты: идемпотентность и версии `Context`, атомарность патчей, optimistic
concurrency, provenance/`Why`/`Sources`, детерминизм хешей и культур,
жизненный цикл портов, предикаты/`Many`/`Optional`, приоритеты, no-op без
коммита, бюджеты (runs/iterations/time), изоляция ошибок, snapshot isolation,
реальный параллелизм и отмена соседей, `Effects`, HITL-возобновление, стадии
с `reopen` и wake-режимами, типизированный доступ по `Port`,
`TimeProvider`, явная регистрация типов, канонический JSON, статические
контракты, трассы/`ITraceStore`, JSON- и файловая персистентность, сессии
(InMemory/File/SQLite), `Context.At`, replay-верификация, live-progress,
иерархия `ActivitySource`-активностей, `AnyOf`, `Join`, `Scope`/`Unscoped`,
`Branch`/`Merge`, DI-сервисы и `Application.Override`, outbox-доставка с
идемпотентностью/ошибками/retry, `FakeChatClient`/`ReplayChatClient` и
инструменты `Microsoft.Extensions.AI`, сценарии со стабами, инъекцией сбоев,
агрегацией ожиданий и golden-снимками, детерминированные метрики/JSON-дифф/
citations, датасеты и отчёты `EvalRunner`, ASP.NET Core endpoint'ы `/run`,
`/stream` (SSE), `/contracts`, `/traces`, CLI `run`/`contracts`/`traces`,
`RuntimeResources` (typed/keyed registry, extras, владение/LIFO-закрытие,
`ResourceScope`, `IdFactory`), DevOps-пример с собственными доменными
классами/функциями и DI, снимок публичного API и паритет демо.

Публичный API зафиксирован тестом `PublicApiTests` и файлом
`tests/Reactifact.Tests/PublicApi.approved.txt`. Осознанное изменение контракта
обновляет снимок командой:

```bash
UPDATE_PUBLIC_API=1 dotnet test
```
