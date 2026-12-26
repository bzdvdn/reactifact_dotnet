# Базовые концепции

Reactifact представляет состояние приложения как версионируемый типизированный
контекст и оркестрирует работу через реактивные потоки. Ядро (`Reactifact`) не
зависит от AI-провайдеров и баз данных.

## Артефакты и Context

- `Artifact<T>` — неизменяемый хэндл: `Id`, `Data`, `Version`, `ContentHash`,
  `CreatedAt`, `ProducedBy`. Равенство по идентичности (id, версия, хеш).
- `Context` хранит активные артефакты, историю версий, provenance-связи,
  события, коммиты, ожидающие HITL-вопросы и outbox-действия.
- `Create<T>(data, id?)` идемпотентно создаёт seed; `Update<T>` создаёт новую
  версию с optimistic concurrency (`ArtifactConflict`); `Delete` удаляет.
- Изменения в runtime идут через `Patch` и `ApplyPatch`: операции применяются
  атомарно одним коммитом либо не применяются вовсе; no-op патч не создаёт
  коммит.
- `IReadOnlyContext` даёт узлам чтение, историю, связи и `Why`/`Sources`, но
  запрещает запись.
- `Clone()`/`Branch()` создают изолированные копии; `Merge(other, policy?,
  resolvers?)` сливает артефакты и provenance и может разрешать конфликты
  одинаковых id по типу payload через `(mine, theirs) => resolved`.

## Хеши и детерминизм

`Hashing` и `ContextHashing` сериализуют канонический JSON (сортировка ключей,
инвариантная культура, нормализация чисел). Повторный запуск того же flow с
теми же входами даёт тот же хеш контекста. `JsonDefaults.Options` — общая
конфигурация сериализатора. Канонический профиль .NET детерминирован внутри
.NET; побайтовое совпадение с Python-хешами не гарантируется из-за различий
type id и JSON-профиля.

## Provenance

`Context.Link`/`Unlink` добавляют типизированные связи: `derived_from`,
`supported_by`, `extracted_from`, `materialized_from` и пользовательские.
`RelationName` содержит string-backed константы. `Related`, `Incoming`, `Why`
(BFS-объяснение) и `Sources` (локаторы источников) делают ответы
аудируемыми. Узлы flow автоматически связывают триггерные входы с выходами
(`DerivedFrom`), если не передано `provenance: null`.

## Flow, порты и узлы

```csharp
var flow = new Flow("pipeline");
var input = flow.Input<Question>();
var enriched = flow.Node<Enriched>("enrich", Enrich, Inputs.Of(("question", input)));
flow.Output(enriched);
```

Порты выбирают тип артефакта и событие жизненного цикла:

| Метод | Смысл |
| --- | --- |
| `Created()`, `Updated()`, `Changed()`, `Deleted()` | Фильтр события |
| `Readonly()` | Читать существующие артефакты без пробуждения на создание |
| `Where(predicate)` | Предикат по payload |
| `Debounce()` | Схлопывать несколько событий в одно пробуждение |
| `Optional()` | Вход может отсутствовать |
| `Many()` | Прочитать все подходящие артефакты |
| `Unscoped()` | Исключить привязку из scope-корреляции узла |
| `Case<U>()` | Типизированная ветка из интерфейса/union-результата |

`flow.Output(port)` помечает выходы для контрактов/сериализации. `Describe()`,
`Mermaid()` и `Wiring()` отдают статические контракты; `MapReactifact`
показывает их в веб-UI.

### Композиция

- `flow.AnyOf(portA, portB, …)` объединяет несколько портов в один вход.
  Типизированный `AnyOf<T>` требует одинаковый payload; нетипизированный
  поддерживает разные типы через `ctx.GetAny(name)`.
- `flow.Join(a, b, c, keyA, keyB, keyC)` коррелирует 2–3 триггерных порта по
  ключу и пробуждается, когда для каждого есть артефакт с общим ключом. Каждый
  тип артефакта может встречаться в группе один раз; несколько same-type
  артефактов с одним ключом падают fail-loud с `AmbiguousJoinError` до коммита,
  если не задана явная политика `onDuplicate: JoinDuplicatePolicy.LatestBy(...)`/
  `FromSelector(...)`. `Replay.VerifyState`/`RecordProvenance` защищают повтор в
  том же Context, а `flow.Warnings()` сообщает `join_multiple_producers`.
- `Scope.ByField("QueryId")` (или `Scope.ByKey`) коррелирует входы с
  триггером; `WithOwner<T>()` ограничивает корреляцию артефактами-владельцами
  указанного типа (аналог Python `Scope(field, Model)`). Применяется через
  `scope:` при регистрации узла/стадии.
- `Inputs.Of(("a", portA), ("b", portB))` привязывает порты по именам.

### Авторинг узлов

**Канонический стиль — типизированные `[Node]`-методы.** C#-аналог
Python-инъекций по аннотациям — явная сигнатура метода, которую понижает
`Reactifact.Generators` (reflection binder — fallback). Параметры — типизированные
входы (`Artifact<T>`, payload `T`, списки или `[FromInput("...")]`) и специальные
коллабораторы (`Progress`, `Changes`, `Outbox`, `Human<TOut>`, `Access`,
`IReadOnlyContext`, `RuntimeResources`, `ArtifactEvent`, `IProgress<string>`,
`CancellationToken`); сервисы — через `[FromService]`. Возврат — доменные
значения (`T`, nullable `T`, `Linked<T>`, `Updated<T>`, `NodeOutput<T>`) в
sync/`Task`/`ValueTask`-форме:

```csharp
[Node]
public static Linked<Answer> Build(Artifact<Question> question, Changes changes, Progress progress)
{
    progress.Report("Building answer…");
    changes.Create(new AuditEntry(question.Id), $"audit:{question.Id}");
    return new Linked<Answer>(new Answer(question.Data.Text), id: $"answer:{question.Id}");
}
```

Шаги остаются тонкими: вызывайте чистую доменную функцию/сервис, не
принимающие `NodeContext`. `NodeContext<TOut>` — низкоуровневый escape hatch для
динамических/императивных узлов, рецептов/адаптеров и inline-лямбд, а не
основной способ описания доменных шагов.

**Низкоуровневые helper-ы (`NodeContext<TOut>`):**

- `NodeContext<TOut>`: `Get/Value/GetAll/TryGet`, `Ask<TAnswer>`,
  `Outbox(...)`, `Create/Update/Delete/Link/Unlink`, `Progress`, `Changes`,
  `Resources`, `CancellationToken`, `Context`.
- `Changes` (внедряется автоматически и доступен в `NodeContext`) —
  высокоуровневый фасад эффектов: `Create/CreateOnce/Update/Delete/Link/Unlink`.
  Побочные артефакты могут отличаться по типу от объявленного выхода узла.
- `Linked<T>` = create с явным id и provenance-ссылками; `Updated<T>` =
  update по id с опциональной ожидаемой версией.
- `NodeOutput<T>.None` — типизированный no-op; `NodeOutput.None` — без типа.
- `ctx.Ask<TAnswer>(question, kind)` / `Human<TOut>.Ask<TAnswer>(...)` создаёт
  артефакт `PendingQuestion` и ставит flow на паузу; после `ResolveQuestion` и
  повторного запуска flow продолжает работу.

### Типизированные ожидания (expectations)

Прикрепите заранее зарегистрированные ожидания к узлу, чтобы проверять
созданные артефакты до коммита. `Expectation` задаёт `Id`, опциональный
`ArtifactType` (короткое имя, полное имя или стабильный type id), dotted-путь
`Field`, `Op`
(`Eq`/`Ne`/`In`/`NotIn`/`Exists`/`NotExists`/`Gt`/`Ge`/`Lt`/`Le`/`Contains`/`Matches`),
`Value`, опциональные `Description` и `Message`. Перегрузки `Node` принимают
`expectations` и `onExpectationViolation` (`ExpectationAction.Block` по
умолчанию или `ExpectationAction.Flag`):

```csharp
var answer = flow.Node<Payment>("pay", BuildPayment, Inputs.Of(("req", request)),
    expectations:
    [
        new Expectation
        {
            Id = "positive-amount",
            ArtifactType = nameof(Payment),
            Field = "amount",
            Op = ExpectationOp.Gt,
            Value = 0,
        },
    ],
    onExpectationViolation: ExpectationAction.Block);
```

`Block` бросает `ExpectationViolation` до коммита генерации (патч не
применяется); при `RunConfig.IsolateErrors` узел изолируется как при других
ошибках. `Flag` записывает артефакт `ExpectationResult` и trace-решение
`expectation_failed` (`RunTrace.Decisions`) и продолжает запуск.
`CompiledFlow.ExpectationManifest` (`flow.ExpectationManifest()`) —
content-addressed (`ManifestSha256`) и предварительно засевается в `Context`
до первого запуска; `AuditReport.ExpectationManifests` /
`ExpectationResults` и Markdown-отчёт содержат его. Дубли id или
некорректные op-значения ломают валидацию flow. `Expectations.BuildManifest` и
`Expectations.Evaluate` доступны для прямого использования.


## Runtime

1. События сопоставляются с портами и узлами.
2. Узлы выполняются детерминированными генерациями. `MaxConcurrency` включает
   реальный параллелизм, но коммиты применяются последовательно в стабильном
   порядке приоритета/работы, поэтому хеш не зависит от порядка завершения.
3. `Budget` ограничивает запуски, итерации, время, суммарные LLM-токены и
   стоимость; исходы: `Completed`, `BudgetRunsExceeded`, `BudgetTimeExceeded`,
   `IterationsExhausted`, `BudgetTokensExceeded`, `BudgetCostExceeded`,
   `QuotaExceeded`. `RunResult` отдаёт итоги токенов и стоимость; квота
   проверяется по принципалу через `RuntimeResources.Quota`.
4. `IsolateErrors` фиксирует ошибки узлов и продолжает; fail-loud отменяет
   соседей через связанный cancellation token.
5. `RunConfig` управляет трассами (`Traces`, `TraceStore`), progress-sink,
   `Resources`, `Services`, `ResourcesFactory`, outbox `Dispatcher`, retry и
   редактором трасс.
6. `ResourceContext` передаёт `SessionId`, метаданные `Request` (`branch`,
   `parent_run_id`, `scope`, `trace_metadata`) и `Tick` в ресурсы и трассы.

## HITL и outbox

- `PendingQuestion` хранит текст вопроса, `QuestionKind`, тип ответа и
  резолюцию. `Context.ResolveQuestion(id, answer)` фиксирует ответ человека;
  следующий запуск создаёт типизированный артефакт-ответ и будит зависимые узлы.
- `PendingAction` записывает внешний побочный эффект как состояние.
  Настроенный `IOutboxDispatcher` доставляет его после коммита;
  `OutboxRetryPolicy` повторяет с backoff, `OnDispatchError` получает ошибки.
  `Application.FlushPendingActionsAsync` дренирует ожидающие действия без
  запуска узлов для старта/ручного восстановления; в `Reactifact.Hosting`
  есть опциональный relay `AddReactifactOutboxWorker`; доставка at-least-once,
  диспетчер должен быть идемпотентным по ключу.

## Источники (`ISource`)

`ISource` описывает retrieval/resolve вне ядра агента:

- `SourceRef` содержит `SourceId`, `Locator`, `Fragment`, `Title`, `Excerpt`,
  `Score`, `QueryId` и metadata, а также стабильный SHA-1 `StableId()`.
- `SourceSearch.SearchAsync(resources, query, ownerId, limit)` опрашивает все
  зарегистрированные источники, ранжирует по score, скоупит по owner/query id
  и возвращает стабильные id.
- Встроенные: `FileSystemSource`, `CsvSource` (возвращает структурную
  `SourceTable`), `WebSource` (ленивая загрузка HTTP + кэш, HTML→текст) и
  `Reactifact.Knowledge.IndexSource` (векторный/гибридный поиск по пайплайну).
- Flow-рецепты: `flow.AddSearchSources(port)` делает fan-out по источникам и
  создаёт идемпотентные артефакты `SourceRef`; `flow.AddMaterializeDoc<TDoc>`
  лениво резолвит ссылки в документы со связью `materialized_from`, опциональным
  `docFactory`, маппингом полей и callback-ом ошибок.

## Сценарии, eval и тестирование

- `ScenarioLab` — детерминированные сценарии с `Stub<T>`, `Fault<T>`,
  ожиданиями (`Expect`, `ExpectAbsent`, `ExpectRelation`, `ExpectOutcome`,
  `ExpectGolden`, …) и агрегацией ошибок.
- `EvalRunner` прогоняет `EvalDataset<TInput, TExpected>` через сценарии с
  `Metrics` (`Exact`, `Text`, `Numeric`, `Contains`, `Json`, `Citations`),
  выдаёт `EvalReport` в JSON и поддерживает параллельное выполнение с
  ограничением конкурентности и callback завершения. `EvalDatasetJson` читает и
  сохраняет типизированные JSON/JSONL-датасеты.
- `OnlineEvaluator` оценивает живые трассы из `ITraceStore`, ожидая sync/async
  `OnlineEvalMetric` (например `LLMJudge`), ставит теги прохождения/провала и
  агрегирует отчёт — см. [Наблюдаемость и оценка](observability.md).
