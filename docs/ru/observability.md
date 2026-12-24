# Наблюдаемость и оценка

## Трассы запусков

Включите трассировку в `RunConfig` (`Traces = true`, опционально `TraceStore`)
или через `Application.WithTraces()` / `WithTraceStore(store)`.

`RunTrace` записывает:

- `Id`, `Flow`, `Outcome`, `StartedAt`, `DurationMs`, `Runs`, `Iterations`,
  `Errors`, финальный `Hash`;
- `Generations` и `NodeSpan`: имя узла/агента, стадия, триггер, контракт,
  чтения, записи/write refs, provenance-связи, committed/succeeded/isolated,
  ошибка и длительность;
- `ToolCallSpan` и `LlmCallSpan` (сообщения, ответ, reasoning, tool calls,
  токены), если провайдеры/инструменты трассируются;
- `SessionId`, `Scope`, `Branch`, `ParentRunId` (из `ResourceContext`), id
  заданных/возобновлённых вопросов, `Metadata`, `TraceTruncated`.

`RunConfig.Resources.Redactor` (`IRedactor`, `RegexRedactor`, `NoopRedactor`)
редактирует текст трасс (preview артефактов, LLM-сообщения/ответы/reasoning,
аргументы/вывод/ошибки инструментов), не меняя живой `Context`.

`ActivitySource`-спаны публикуются через `ReactifactTelemetry` для
`reactifact.run` и узлов/LLM/инструментов; подключите OpenTelemetry exporter.

## Дашборд трасс и API

ASP.NET Core адаптер отдаёт Python-паритетные HTML-страницы и JSON API:

- `GET /traces`, `GET /traces/{id}` — список/детали трассы с timeline, спанами,
  LLM/tool-вызовами, артефактами, provenance и аннотациями.
- `GET /sessions`, `GET /sessions/{id}`, `GET /hitl` — сессии и ожидающие
  вопросы.
- `GET /contracts`, `/contracts/describe`, `/contracts/mermaid`,
  `/contracts.md`, `/api/contracts` — статические контракты.
- JSON API `/api/ui/*`: фильтры (agent, type, outcome, errors, session, tag,
  branch, parent, scope, dates), теги/аннотации, сравнение, экспорт, диаграмма,
  колонки трасс (`/api/ui/columns`).
- Колонки трасс (`ReactifactApiOptions.TraceColumns`, `TraceColumns.Chat()`)
  проецируют поля сессии/запуска (например `Question`, `Answer`, `Sources`).
  JSON-массивы выводятся как JSON-текст (как в Python), а короткие и полные
  имена типов в contract-чипах схлопываются в один полный.

## Структурированные логи (`Reactifact.Logging`)

Ядро использует `Microsoft.Extensions.Logging.Abstractions` и по умолчанию
молчит. `Reactifact.Logging` настраивает коррелированные консольные/файловые
логи:

```csharp
using Reactifact.Logging;

using var logging = ReactifactLogging.Configure(); // human-консоль
using var jsonLogs = ReactifactLogging.Configure(options =>
{
    options.Format = "json";
    options.Level = Microsoft.Extensions.Logging.LogLevel.Debug;
    options.File = new LogFileOptions { Path = "logs/reactifact.log", Rolling = "day", RetainDays = 7 };
});
```

ASP.NET Core:

```csharp
builder.Logging.ClearProviders();
builder.Logging.AddReactifactLogging(builder.Configuration);
```

Секция `appsettings.json` `Reactifact:Logging`:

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

Env-переопределения: `REACTIFACT_LOG_LEVEL` (fallback `LOG_LEVEL`),
`REACTIFACT_LOG_FORMAT=human|json` (fallback `LOG_FORMAT`),
`REACTIFACT_LOG_CONSOLE=0|1`, `REACTIFACT_LOG_FILE`,
`REACTIFACT_LOG_FILE_ROLLING=day|none`, `REACTIFACT_LOG_RETAIN_DAYS`.

`LogContext` (AsyncLocal) добавляет корреляционные поля (`run_id`,
`session_id`, `generation`, `agent`, `request_id`); `LogContext.Bind("tenant",
"acme")` — доменные поля. Логи пишут метаданные (статусы, длительности,
счётчики, id артефактов/инструментов), но не промпты, payload артефактов и
аргументы инструментов. `RuntimeResources.LoggerFactory`/DI `ILoggerFactory`
имеют приоритет над глобальным factory.

## ScenarioLab

`ScenarioLab` запускает детерминированные регрессионные сценарии:

```csharp
var lab = new ScenarioLab(() => flow.BuildApplication());
var scenario = lab.Scenario("happy-path")
    .Stub<IClock>(...)
    .Fault<IPayments>(new PaymentException("boom"))
    .Expect<Answer>(answer => answer.Text.Contains("3580"))
    .ExpectRelation<Answer, Question>(Relations.SupportedBy)
    .ExpectGolden("golden/happy-path.json");
var result = await scenario.RunAsync();
```

`Fault<T>` работает через `DispatchProxy` (только интерфейсы), ошибки ожиданий
агрегируются в `ScenarioAssertionException`, golden-снимки — детерминированный
JSON.

## Аудируемые отчёты и хеширование контекста

`Audit.BuildReport(context, answer)` превращает завершённый запуск в
переносимый отчёт (`AuditReport`, JSON или Markdown): хеш содержимого ответа,
цепочку провенанса с хешами артефактов, рёбра связей, локаторы источников и
`ContextSha256`.

`ContextHashing.ContextHash(context)` покрывает каноническое **состояние**:
версию контекста, id/тип/версию и канонический хеш содержимого каждого
артефакта, а также связи. Таймстемпы исключены, поэтому одинаковое состояние
хешируется одинаково. Это не хеш кода, модели или промпта: другой текст меняет
хеш содержимого ответа, но семантически то же состояние, полученное другой
моделью, промптом или версией кода, даст тот же хеш.

Поэтому отчёты записывают версии рядом с хешем: `AuditReport.CodeVersion`
(`REACTIFACT_CODE_VERSION`, иначе версия пакета), `ModelId` (явный ресурс
`model_id`, свойство `Model` зарегистрированного провайдера или имя типа
провайдера), `PromptVersion` и `Metadata` (например, доменный
`policy_version`).

```csharp
var report = Audit.BuildReport(
    result.Context,
    result.Require<Reply>(),
    sessionId: "support-1",
    promptVersion: "support:v2",
    metadata: new Dictionary<string, string> { ["policy_version"] = policyVersion });
Console.WriteLine(Audit.ReportToMarkdown(report));
```

## Офлайн-оценка

- `Metrics`: `Exact`, `Text`, `Numeric`, `Contains`, `Json`/`JsonDiff`,
  `CitationScore`, `Citations`.
- `EvalCase<TInput, TExpected>`, `EvalDataset<TInput, TExpected>`,
  `EvalRunner`, `EvalReport` (`ToJson()`, `EnsurePassed()`),
  `EvalFailedException`.
- `EvalRunner.RunAsync(..., maxConcurrency, onResult, ct)` выполняет кейсы с
  ограниченным параллелизмом, сохраняя порядок результатов по датасету и
  вызывая `onResult` по завершении кейса; `maxConcurrency: 1` — последовательно.
- `EvalDatasetJson` загружает/сохраняет типизированные датасеты в JSON
  (`{"name","cases"}` или совместимый с Python `{"name","examples"}`, плюс
  алиасы `id`/`input`/`expected`) или JSONL (`.jsonl`/`.ndjson`, по кейсу на
  строку).
- Retrieval-оценка: `RetrievalCase`, `RetrievalMetrics`, `RetrievalEvaluator`,
  `RetrievalReport`, `KnowledgeEval.EvaluatePipelineAsync`.

## Online evaluation

`OnlineEvaluator` сэмплирует завершённые трассы из `ITraceStore`, оценивает их,
тегирует прохождения/провалы в review-хранилищах и агрегирует результат.

```csharp
var evaluator = new OnlineEvaluator(traceStore, new OnlineEvalConfig
{
    Evaluators =
    [
        OnlineMetrics.OutputPresent("answer"),
        OnlineMetrics.NoErrors(),
        OnlineMetrics.TrajectoryMatch("superset", steps: "agents"),
        LLMJudge.Correctness(provider), // асинхронная метрика
    ],
    SampleRate = 0.5,
    Strategy = "random",
    Seed = 42,
    Limit = 100,
    Tag = "eval",
    FailureTag = "eval:failed",
    Annotate = true,
    PassedThreshold = 1.0,
});
var report = await evaluator.RunOnceAsync();
```

- `OnlineEvalConfig` фильтрует по session/outcome/tags, выбирает `head` или
  seeded `random` сэмплирование, опционально даёт `ContextProvider` (полный
  текст) и `ReferenceProvider` (эталонная траектория/поля).
- `OnlineEvalInput` содержит `Trace`, опциональный `Context`, `Inputs`,
  `Outputs` (`answer`, `sources` или `artifacts`) и `ReferenceOutputs`.
- `OnlineEvalMetric` имеет sync- и async-конструкторы и
  `ScoreAsync(input, cancellationToken)`; `OnlineEvaluator` его ожидает.
  Синхронное свойство `Evaluate` оставлено для совместимости и бросает
  исключение у асинхронных метрик.
- `LLMJudge` строит асинхронные online-метрики (`Correctness`, `Relevance`,
  `Faithfulness`, `Metric`, `ScoreAsync`) со строгим JSON-промптом и терпимым
  парсингом (`Parse`): bool, continuous-оценки, явные `choices`, частичный JSON
  и fallback по тексту. Рубрики: `CorrectnessInstructions`,
  `RelevanceInstructions`, `FaithfulnessInstructions`.
- `OnlineMetrics`: `OutputPresent`, `NoErrors`, `TrajectoryMatch`
  (`strict`/`unordered`/`subset`/`superset`; шаги `agents`/`events`/`reads`/
  `writes`).
- `OnlineReport`: `Overall`, `Aggregate()`, `ToDictionary()`, `ToJson()`,
  `Render()`, счётчики `Sampled/Evaluated/Skipped/Annotated/Failed`.
- `RunForeverAsync(interval, stopToken, maxBatches)` повторяет батчи и логирует
  ошибки, не останавливая цикл.
- ASP.NET Core эндпоинты через `app.MapOnlineEval(evaluator)`:
  `POST /api/evals/run`, `GET /api/evals/report`, `GET /api/evals/summary`.
  DevOps-пример монтирует их и имеет режим CLI `online-eval`.

## Ограничения

- Детерминированные текстовые метрики сравнивают точно после нормализации
  пробелов; для семантической оценки используйте метрики `LLMJudge`.
- Нет встроенного OTLP-exporter и retention-политик трасс, кроме лимитов
  хранилищ; подключите OpenTelemetry к `ActivitySource`.
