# ADR 0001: Порт ядра Reactifact на .NET

- **Статус:** принято (v0.1)
- **Дата:** 2026-12-23
- **Контекст:** Python-фреймворк Reactifact (`../CTXSPACE`) — типизированные
  реактивные графы агентов: `Flow` из типизированных портов, версионируемый
  `Context`, атомарные патчи, provenance, replay.

## Решение

Портировать на .NET 10 **ядро** Reactifact, а не весь фреймворк (80k строк
Python). Ядро — это `Context`/`Artifact`/`Patch`/`Commit`, provenance и хеши,
`Flow`/`Port`/`NodeHandle`/стадии, реактивный runtime, бюджеты, HITL,
`Effects`. Провайдеры LLM, knowledge, eval, traces, CLI, HTTP/MCP — отдельные
этапы и/или интеграция с экосистемой .NET.

### Ключевые решения

1. **Явная привязка входов вместо интроспекции аннотаций.** В C# нет
   `Annotated[T, ...]` и `get_type_hints`; узел получает `NodeContext`, а
   входы описаны словарём `имя → Port`. Типизированное чтение:
   `ctx.Get<T>(name)` / `ctx.Value<T>(name)` / `ctx.GetAll<T>(name)`.
   Опциональность и множественность выражаются портами (`Optional()`,
   `Many()`), а не nullability-аннотациями.
2. **`NodeOutput<T>` + `Effects`.** Возврат значения из узла — основной путь
   (create/refresh, `Updated` с optimistic concurrency, `Deleted`, `Human`);
   `ctx.Effects` — низкоуровневый escape hatch. Оба источника операций
   сливаются в один `Patch` на узел.
3. **Иммутабельные артефакты и снапшот генерации.** Все узлы генерации
   читают одно состояние `Context`; коммиты применяются после завершения
   всех узлов в детерминированном порядке (приоритет + стабильная
   сортировка). Параллельное исполнение (`MaxConcurrency`) не влияет на
   итоговый хеш.
4. **Детерминированные auto-id.** `prefix:triggerId:hash12` при наличии
   триггера, иначе `prefix:contentHash12`. Повторный запуск на тех же данных
   даёт те же id.
5. **Type id — полное имя CLR-типа** (с заменой `+` на `.`), с переопределением
   через `[ArtifactType("...")]`. Это исключает коллизии одноимённых
   вложенных типов. Хеши считаются по каноническому JSON (сортировка ключей,
   `InvariantCulture`) и **не претендуют на побайтовое совпадение с Python**.
6. **Один писатель, бюджет — бэкстоп циклов.** Как и в Python-версии, у
   реактивного графа нет структурной гарантии завершения: цикл
   останавливается бюджетом (`MaxRuns`/`MaxIterations`/`MaxDuration`).
7. **HITL без отдельного сервиса.** `NodeOutput.Human<T>` создаёт
   `PendingQuestion`; `Context.ResolveQuestion` переводит его в `resolved`;
   на следующем запуске runtime создаёт типизированный артефакт ответа
   (`answer:{questionId}`) и будит зависимые узлы.
8. **Стадии — барьеры с quiescence.** `flow.Stage(name, reopen, wake)`
   компилируется в `CompiledStage`; события, релевантные только следующим
   стадиям, остаются в очереди; `reopen` возвращает управление на раннюю
   стадию при появлении подходящих событий.

## Последствия

- **Плюсы:** ядро переносится без потерь по семантике; API идиоматичен для
  C#, легко добавляется source generator и AOT-совместимая регистрация;
  тесты фиксируют контракт планировщика; демо из Python-версии работает 1:1
  по смыслу и воспроизводимости.
- **Минусы:** часть динамики Python (автовывод входов по аннотациям,
  `Annotated`-метаданные, pydantic-валидация) отсутствует и требует явного
  кода; полный паритет с Python-версией — многоэтапная работа (см. дорожную
  карту в README).
- **Не портируется в v0.1:** сериализация `Context`, traces, `ScenarioLab`,
  `Join`/`AnyOf`/branch, DI-ресурсы, Outbox-диспетчер, провайдеры LLM,
  knowledge/eval, CLI/HTTP/MCP.

## Уточнения v0.2 (итоги архитектурного ревью)

- **`IReadOnlyContext` в `NodeContext`.** Узел больше не может мутировать
  `Context` напрямую: он видит только read-only интерфейс, а запись идёт через
  `NodeOutput`/`Effects`. Это делает snapshot isolation обязательным
  контрактом, а не соглашением.
- **Прямые мутации — некоммитируемые seed-операции.** `Context.Create/Update/Delete`
  документированы как setup-путь без `Commit` и без изменения `Context.Version`;
  все переходы runtime идут через `ApplyPatch`.
- **Реальный параллелизм и отмена.** `MaxConcurrency` запускает узлы через
  `Task.Run` (включая синхронные CPU-bound), результаты индексируются в порядке
  работы, коммиты применяются последовательно. При fail-loud ошибка отменяет
  соседей через связанный CTS и оборачивается в `NodeExecutionException`.
- **Типизированные входы.** Кроме имени привязки, узел может читать вход по
  экземпляру `Port`: `ctx.Value<T>(port)` — строковые ключи остались для
  контрактов и обратной совместимости. `Node` имеет две перегрузки
  (sync/async), а no-op выражается `NodeOutput<T>.None`.
- **Компиляция и приложение разделены.** `Flow.Compile()` возвращает
  `CompiledFlow`; `CompiledFlow.CreateApplication(config)` /
  `Flow.BuildApplication(config)` дают исполняемое приложение.
- **Меньше рефлексии.** `ArtifactTypes.TryResolve` больше не сканирует
  AppDomain: типы регистрируются явно (`ArtifactTypes.Register<T>()`).
  `Artifact<T>` стал sealed-классом с internal-конструктором и равенством по
  `(Id, Version, ContentHash)`; создание по runtime-типу идёт через
  закешированное expression-дерево.
- **Публичный контракт и документация.** Один публичный тип на файл, XML-доки
  на весь публичный API (CS1591 включён), `TreatWarningsAsErrors`,
  `GenerateDocumentationFile`, встроенные анализаторы, `.editorconfig`,
  `Directory.Build.props`, `global.json`, метаданные NuGet-пакета, лицензия MIT
  и CI. `Context(TimeProvider)` позволяет детерминированно тестировать время;
  канонический JSON нормализует числа (`1` и `1.0` хешируются одинаково).

## Уточнения v0.3: контракты и трассы

- **Статические контракты** отделены от рантайма: `WiringReport` строится из
  того же `CompiledFlow`, который исполняет runtime (входы, выходы, узлы,
  привязки, стадии, wake-рёбра), и сериализуется в JSON без отдельной схемы.
- **Трассы — in-memory модель с подключаемым хранилищем.** `RunConfig.Traces`
  включает сбор `RunTrace` (генерации + `NodeSpan`: триггер, reads, writes,
  committed, succeeded/isolated, error, output kind, длительность).
  `ITraceStore` — точка расширения (сейчас `InMemoryTraceStore`); ошибки
  сохранения трассы подавляются, потому что наблюдаемость не должна менять
  результат запуска.
- **Публичный API под approval-тестом.** `PublicApiTests` снимает
  рефлексивный снимок экспортируемой поверхности в `PublicApi.approved.txt`;
  случайное изменение контракта ломает тест, осознанное — обновляет снимок.
  Это заменяет тяжёлую настройку `PublicApiAnalyzers` на текущем этапе.

## Уточнения v0.4: персистентность, сессии и replay

- **Снимок контекста — полный и проверяемый.** `ContextSerializer` сохраняет
  активные/удалённые артефакты, историю версий с `CommitId`, provenance,
  события и коммиты. При восстановлении тип берётся только из явно
  зарегистрированных (`ArtifactTypes.Register<T>()`, встроенные модели — в
  статическом конструкторе), а payload сверяется с сохранённым content hash;
  подмена или неизвестный тип дают `ContextSerializationException`.
- **Версии атрибутируются своим коммитам.** Исправлена ошибка, из-за которой
  `CommitId` последней версии каждого артефакта перезаписывался текущим
  коммитом; теперь коммит помечает только записанные им ревизии — без этого
  не работают ни аудит, ни `Context.At(version)`.
- **Хранилища сессий — интерфейс + две реализации в ядре.** `ISessionStore`
  реализуют `InMemorySessionStore` и `FileSessionStore` (атомарная запись,
  base64url-имена файлов для любых id). SQLite-хранилища
  (`SqliteSessionStore`, `SqliteTraceStore`) вынесены в отдельный пакет
  `Reactifact.Sqlite`, чтобы ядро осталось без внешних зависимостей.
- **Replay как проверка детерминизма.** `Replay.VerifyAsync` снимает JSON сида
  до прогона, выполняет приложение, восстанавливает сид из снимка и запускает
  ещё раз; результат верифицирован, когда совпали хеши, исходы и (если задан)
  ожидаемый хеш. Недетерминированный узел обнаруживается тестом.
- **История без побочных эффектов.** `Context.At(version)` восстанавливает
  состояние после указанного коммита (0 — сид) по истории версий и журналу
  операций коммитов; хеш восстановленного состояния совпадает с хешем,
  зафиксированным после этого коммита. События и «некоммитируемые» связи
  версионированием не покрываются.

## Уточнения v0.5: наблюдаемость

- **OpenTelemetry через стандартный `ActivitySource`.** Ядро не тянет
  OpenTelemetry SDK: оно публикует активности `reactifact.run` →
  `reactifact.generation` → `reactifact.node` в источнике `Reactifact` с
  тегами (flow, outcome, runs, iterations, errors, hash; generation:
  events/scheduled/committed; node: стадия, приоритет, триггер, output kind,
  succeeded/isolated, error) и выставляет `ActivityStatusCode.Error` для
  ошибок и незавершённых исходов. Экспорт (OTLP, консоль, коллектор)
  подключается слушателем на стороне приложения.
- **Live-progress через `IProgress<ProgressEvent>`.** `RunConfig.Progress`
  получает `RunStarted/GenerationStarted/NodeStarted/NodeCompleted/
  GenerationCompleted/RunCompleted`; события синхронные, best-effort:
  исключение sink-а подавляется и не влияет на бизнес-результат. Тесты
  используют `Collection(DisableParallelization = true)` и фильтр по
  `reactifact.flow`, чтобы глобальный `ActivityListener` не пересекался с
  другими тестами.
- **Наблюдаемость не меняет состояние.** Активности и progress-события не
  входят в `context_hash`; `RunTrace`, как и раньше, включается отдельным
  флагом `Traces`.

## Уточнения v0.6: композиция графа

- **`AnyOf` как порт-обёртка.** `PortState.AnyOfPorts` хранит порты-листья;
  матчинг событий и разрешение входов делегируются листьям. Типизированный
  `AnyOf<T>(params Port<T>[])` покрывает один тип payload, нетипизированный
  `AnyOf(params Port[])` — смешанные типы через `GetAny/GetAllAny`. Внешние
  `Created/Updated` на обёртке не переопределяют события листьев.
- **`Join` — коррелированный all-of по явным селекторам ключа.** `Flow.Join`
  помечает исходные порты общей `JoinGroup` с `JoinMember` (селектор ключа);
  порты возвращаются как кортеж и должны быть привязаны к узлу все вместе
  (проверяется статической валидацией). Runtime при матчинге события joined-
  порта проверяет наличие артефактов всех участников с тем же ключом; при
  разрешении входов joined-привязки фильтруются по этому ключу. Полная группа
  по умолчанию дебаунсится: в одной генерации узел запускается один раз.
  Ключи `null` нормализуются в пустую строку.
- **`Scope` как поле-корреляция на узле.** `Flow.Node(..., scope: "QueryId")`
  читает значение публичного свойства/поля из payload триггера и фильтрует
  кандидатов всех обязательных привязок; `.Unscoped()` на порту отключает
  фильтр для конкретного входа. Отсутствие поля у триггера — явная ошибка
  (`InvalidOperationException` с именем поля).
- **`Branch`/`Merge` без изменения исходников.** `Branch()` — изолированный
  `Clone()`. `Merge(other, policy)` собирает `Patch` с недостающими
  артефактами и provenance-рёбрами и применяет его к копии текущего контекста
  (один коммит `merge`), поэтому результат детерминирован по хешу при равных
  ветках. Конфликт — одинаковый id с разным типом/содержимым; политики
  `FailOnConflict` (бросает `MergeConflictException` со списком конфликтов),
  `PreferCurrent`, `PreferOther`. Удаления и очередь событий второй ветки не
  переносятся — это осознанное ограничение.
- **Контракты отражают композицию.** `BindingWiring` получил `AnyOfTypes`,
  `JoinGroup`, `Unscoped`; `NodeWiring` — `Scope`, так что `WiringJson()`
  описывает AnyOf/Join/Scope без исполнения графа.

## Уточнения v0.7: агентные возможности

- **DI через стандартный `IServiceProvider`.** Ядро не зависит от
  `Microsoft.Extensions.DependencyInjection`: `RunConfig.Services`,
  `Application.WithServices/Override<T>` и `NodeContext.GetService<T>/
  TryGetService<T>` работают с любым провайдером (`System.IServiceProvider`).
  `OverrideServiceProvider` — цепочка переопределений поверх базового
  провайдера; отсутствующий обязательный сервис даёт
  `MissingResourceException` внутри `NodeExecutionException`.
- **Outbox — намерение в артефакте, доставка после коммита.** `NodeOutput.Outbox<T>`
  создаёт `PendingAction` идемпотентно по id `action:{idempotencyKey}`:
  `BuildPatch` проверяет снимок контекста и не пересоздаёт уже существующий
  интент (в том числе `dispatched`/`failed`). Runtime вызывает
  `IOutboxDispatcher` после применения патчей генерации и в конце запуска
  (для восстановленных контекстов), в порядке создания. Успех пишется
  патчем-коммитом автора `outbox` (`dispatched`), ошибка — `failed` с
  `Attempts + 1`, `Error` и пробросом исходного исключения; `Context.RetryAction`
  возвращает `failed` в `pending`. Без диспетчера интенты остаются `pending`.
- **AI вынесен в отдельный пакет `Reactifact.AI`.** Ядро остаётся без
  зависимостей; пакет ссылается на `Microsoft.Extensions.AI` и даёт
  `FakeChatClient` (сценарные ответы + запись запросов), `ReplayChatClient`
  (JSONL record/replay с проверкой отпечатка запроса; только текст ответов),
  `AgentTools.Function` (обёртка `AIFunctionFactory`) и `AgentChat`
  (`FunctionInvokingChatClient` + `AskAsync`). Реальные провайдеры подключает
  потребитель через `IChatClient` и DI.
- **Тестируемость без ключа.** `FakeChatClient`/`ReplayChatClient` позволяют
  детерминированно проверять узлы с LLM и replay-сценарии; в `RunTrace`
  спанов LLM/tool-вызовов пока нет — это следующий шаг.

## Уточнения v0.8: ScenarioLab

- **Сценарий как изолированный прогон поверх `Application`.** `ScenarioLab`
  не строит новую фабрику приложения: он берёт базовый `Application`,
  принудительно включает трассировку и добавляет переопределения через
  `Application.Override<T>` (стабы) и `WithDispatcher`/`WithTraces`/копии
  `RunConfig`. Каждый сценарий получает свежий `Context`, заполненный
  `Seed<T>`; базовый `Application` и его сервисы не мутируются.
- **Стабы и фолты.** `Stub<T>(instance)` — простая подмена сервиса.
  `Fault<T>(exception)` создаёт `DispatchProxy` для интерфейса, бросающий
  заданное исключение при любом вызове; ошибка узла проходит обычный путь
  `NodeExecutionException`. Классы (не интерфейсы) не проксируются — это
  ограничение `DispatchProxy`, зафиксированное в README.
- **Ожидания накапливаются.** Все проверки выполняются после прогона и
  собирают список `Failures`; `ScenarioAssertionException` несёт имя
  сценария, список ошибок и `ScenarioResult` для отладки. `ExpectException<T>`
  ищет исключение по цепочке `InnerException`, чтобы сценарий мог ожидать как
  доменную ошибку, так и `NodeExecutionException`.
- **Golden-снимок детерминирован по построению.** `ScenarioResult.GoldenJson`
  сериализует `name/outcome/hash/runs/iterations/errors/error`, артефакты с
  `data` (отсортированы по id), `relations`, `actions`, `questions` и `spans`
  без `StartedAt`/`DurationMs`/`Timestamp`. `ExpectGolden` сравнивает файл
  строково, умеет создавать отсутствующий файл (`createIfMissing`) и
  обновляться через `REACTIFACT_UPDATE_GOLDENS=1`; в тестах проверена
  воспроизводимость между двумя прогонами.
- **Eval вынесен в следующий шаг.** ScenarioLab даёт исполнение и проверки;
  детерминированные метрики и датасеты остаются отдельным модулем.

## Уточнения v0.9: Eval

- **Метрики — чистые детерминированные функции.** `Metrics` возвращает
  `MetricResult(Name, Score 0..1, Passed, Detail)` и не зависит от LLM:
  `Exact`, `Text` (нормализация пробелов), `Numeric` (допуск), `Contains`,
  `Json`/`JsonDiff`, `CitationScore`/`Citations`. `JsonDiff` сравнивает
  структуру (порядок ключей/пробелы не важны, числа по значению, массивы по
  индексу) и возвращает различия `changed`/`missing`/`unexpected` с JSON-путём;
  `Json` конвертирует первую разницу в `Detail`.
- **Датасеты типизированы и неизменяемы.** `EvalDataset<TInput, TExpected>`
  содержит `EvalCase<TInput, TExpected>` с уникальными `Id`; загрузка/сериализация
  датасета остаётся на стороне пользователя (обычный `System.Text.Json`).
- **`EvalRunner` переиспользует `ScenarioLab`.** Каждый кейс запускается как
  сценарий `{dataset}/{caseId}`: доступны seed/стабы/фолты/диспетчер,
  извлечение фактического значения и метрика задаются делегатами. Ошибки
  сценария или извлечения значения перехватываются и фиксируются в
  `EvalCaseResult.Error` (кейс не прерывает датасет). Прогон последовательный —
  детерминированный порядок отчёта.
- **Отчёт детерминирован.** `EvalReport` считает `Total/Passed/Failed/PassRate/
  MeanScore/AllPassed`, `EnsurePassed()` бросает `EvalFailedException` со
  ссылкой на отчёт, `ToJson()` сериализует сводку без таймстемпов; при
  одинаковом датасете и приложении JSON совпадает между запусками (покрыто
  тестом).

## Уточнения v0.10: HTTP-адаптер и доменный пример DevOps

- **ASP.NET Core вынесен в отдельный пакет `Reactifact.AspNetCore`** с
  `FrameworkReference Microsoft.AspNetCore.App`; ядро не зависит от ASP.NET.
  `MapReactifact(application, options)` монтирует минимальные API:
  `POST /run` (JSON-сид → `RunResponse`), `POST /stream` (SSE: `progress` из
  `IProgress<ProgressEvent>`, затем `result` или `error`), `GET /contracts`,
  `/contracts/describe`, `/contracts/mermaid`, `/traces`, `/traces/latest`,
  `/traces/{id}`. `ReactifactApiOptions` задаёт `SeedType` (иначе выводится
  для flow с единственным типом входа), `PathPrefix`, `TraceStore`
  (автоматически включает `WithTraceStore`), `CollectTraces`, `IncludeTrace`.
- **Per-run progress и runtime-типизированный сид.** `Application.RunAsync`
  получил перегрузку с `IProgress<ProgressEvent>`, не мутирующую конфиг;
  `Runtime.RunAsync` принимает per-run progress поверх `RunConfig.Progress`.
  `Context.Create(object)` создаёт артефакт по фактическому CLR-типу — это
  нужно HTTP-адаптеру, десериализующему сид в runtime-тип. `CompiledFlow.InputTypes`
  публикует типы входов для вывода `SeedType`. SSE пишет события через
  `Channel<ProgressEvent>` без блокировки progress-callback'а.
- **Пример `Reactifact.DevOps` демонстрирует сборку Flow из собственных
  классов и функций.** Доменные значения (`UserRequest`, `RoutedProblem`,
  `InvestigationReport`, `FinalReply`), интерфейсы клиентов с фейками и
  чистые функции `DevOpsDomain` не зависят от Reactifact. `DevOpsFlow` —
  тонкий слой: `route`-узел вызывает `DevOpsDomain.Route`, специалисты
  выбираются через `routed.Created.Where(p => p.Domain == ...)`, клиенты
  берутся из DI (`ctx.GetService<T>()`), `reply` собирает любой отчёт через
  `AnyOf`. Доменные функции тестируются отдельно от рантайма.
- **Контракты AnyOf стали точнее.** `WiringReport.Edges` и `Mermaid` для
  AnyOf-привязки эмитят ребро на каждый порт-лист (с его `SourceNode` и
  типом), а `AnyOfTypes` содержит уникальные типы.

## Уточнения v0.11: CLI-адаптер

- **CLI как отдельный dotnet-tool `Reactifact.Cli`.** Команды: `run`,
  `contracts`, `traces`, `version`, `help`. Приложение загружается из уже
  собранной сборки: `--type` (полное/простое имя) и `--member` (публичный
  статический `Application`/`CompiledFlow`/`Flow`); без `--member` CLI берёт
  единственный `Application`-член, иначе требует явный выбор. Сборка ищется в
  уже загруженных (`AssemblyLoadContext.Default`), иначе грузится по пути.
- **Сид и контекст.** `--seed`, `--seed-file`, `--seed -` (stdin) создают
  свежий `Context` через runtime-типизированный `Context.Create(object)`;
  `--context` загружает сохранённый `ContextSerializer` JSON и позволяет
  запускать много-входовые flow (демо) без искусственного `--seed-type`.
  Тип сида выводится из `CompiledFlow.InputTypes`, если он один.
- **Машиночитаемый вывод и коды выхода.** `--json` печатает
  flow/outcome/hash/runs/iterations/errors/artifacts/relations, `--trace`
  добавляет `RunTrace` (включает трассировку через `Application.WithTraces`).
  Коды: 0 — `Completed`, 3 — иной исход, 2 — ошибка аргументов/входа,
  1 — ошибка выполнения. `--max-runs`/`--max-iterations` переопределяют бюджет.
- **Трассы из SQLite.** `traces --db <path>` читает `SqliteTraceStore`
  (список, `--latest`, `--id`), поэтому `Reactifact.Cli` ссылается на
  `Reactifact.Sqlite`; ядро остаётся без зависимостей.
- **VS Code.** В репозитории есть `.vscode` (расширения C# Dev Kit/C#,
  `dotnet.defaultSolution = Reactifact.sln`, задачи build/test/format/run,
  запуск Demo/DevOps) и классический `Reactifact.sln` рядом с `.slnx` для
  совместимости Roslyn/OmniSharp.

## Уточнения v0.12: RuntimeResources

- **Типизированный реестр поверх `IServiceProvider`.** `RuntimeResources`
  хранит ресурсы по CLR-типу или `ResourceKey<T>` (несколько экземпляров
  одного типа), строковые extras, опциональный fallback `IServiceProvider` и
  `IdFactory`. `Resolve<T>/Get<T>/Require<T>/Has<T>` идут по цепочке typed
  (включая override-копии) → fallback-сервисы; ресурс `RuntimeResources` и
  `IServiceProvider` разрешается в сам реестр. `RunConfig.Services` и
  `Application.WithServices/Override` сохранены: `Application` оборачивает
  `Services` в `RuntimeResources`, `Override<T>` делает `WithOverride<T>`-копию,
  поэтому `ScenarioLab.Stub/Fault` продолжают работать без изменений.
- **Владение и scope.** `Register(..., owned: true)` + `DisposeAsync()/Dispose()`
  закрывают owned-ресурсы LIFO (`IAsyncDisposable` → `IDisposable`), собирают
  ошибки в `AggregateException`, очищают список и идемпотентны. Копии
  (`WithOverride`/`WithOverrides`/`WithServices`) не наследуют владение.
  `ResourceScope` (`RuntimeResources.OpenScope/OpenScopeAsync`) строит ресурсы
  на область и закрывает их на выходе. `ResourceContext` заложен для будущих
  per-run фабрик (chat/daemon), пока не подключён.
- **`IdFactory`.** Опциональная фабрика (`CounterIdFactory` — детерминированный
  счётчик) используется для auto-id артефактов без явного id в `Context.Create`
  и seed-артефактов `Application.RunAsync(seed)`; приоритет: явный id →
  `IdFactory` → `AutoIds`. Узлы с триггером по-прежнему получают
  детерминированный `prefix:triggerId:hash`, поэтому `IdFactory` не меняет
  существующие хеши. `Context` принимает `RuntimeResources` (конструктор или
  свойство) и сохраняет их в `Clone`.
- **Доступ из узлов.** `NodeContext.Resources` — основной путь
  (`ctx.Resources.Require<IK8sClient>()`), `ctx.GetService<T>()` —
  совместимый алиас `Resources.Require<T>()`. DevOps-пример переведён на
  `Resources.Require`.

## Уточнения v0.13: типизированные kinds и Scope

- **String-backed kinds вместо C# enum.** `RelationName`, `QuestionKind`,
  `QuestionStatus`, `ActionStatus` — `readonly record struct` с `Value`,
  константными static-свойствами, JSON-конвертером (строка на проводе),
  неявными преобразованиями `string ↔ kind` и операторами сравнения со
  строкой. Это ближе всего к Python `StrEnum`: типизированные константы
  используются везде, где API принимает `string`, кастомные значения остаются
  строками, JSON/снимки/`context_hash` не меняются. `Relations` дополнен
  `ResolvedFrom`/`RefutedBy`/`ContradictedBy`, `All`, `DefaultRelations`.
- **Модели используют типы.** `PendingQuestion.Kind`/`Status` и
  `PendingAction.Status` стали `QuestionKind`/`QuestionStatus`/`ActionStatus`;
  `NodeOutput.Human<T>` принимает `QuestionKind`, runtime и Context сравнивают
  константы, а не литералы. Старые строковые сравнения продолжает работать
  через операторы/неявные преобразования.
- **`Scope` — порт Python `flow.annotations.Scope`.** `ByField(field, aliases)`,
  `ByKey(selector)`, `WithOwner(type)`; неявное преобразование из строки
  сохраняет `scope: "QueryId"`. Runtime читает значение из триггера (owner-id →
  key → field/aliases) и фильтрует кандидатов (owner-артефакты по id, остальные
  по key/полю); отсутствие поля у триггера — явная ошибка, как раньше.
  `NodeWiring.Scope` показывает имя поля или `key`.

## Уточнения v0.14: `[Tool]`-атрибут

- **Декоратор `@tool` в C# — это `[Tool]`.** Атрибут на публичном методе
  (`Name`, `Description`, `Group`, `Tags`, `Destructive`, `RequiresApproval`)
  заменяет обёртку `AgentTools.Function(delegate)` как основной способ
  объявить инструмент. `AgentTools.FromObject(target, resources)` сканирует
  методы, строит `AIFunction` через `AIFunctionFactory` с `JsonDefaults.Options`
  и проверяет уникальность имён.
- **DI в инструментах.** Рекомендуемый путь — конструктор класса инструментов
  (`K8sTools(IK8sClient k8s)`), тогда зависимости вообще не попадают в схему.
  Для параметров-зависимостей в самом методе добавлен `[Injected]`:
  `ConfigureParameterBinding` исключает параметр из JSON-схемы и биндит его из
  `RuntimeResources` при вызове (`MissingResourceException`, если ресурса нет).
- **Метаданные и границы.** `AgentTool` несёт `Name/Description/Function/Group/
  Tags/Destructive/RequiresApproval`. Принудительное approval-gate и
  трассировка tool-call'ов не входят в этот шаг: `FunctionInvokingChatClient`
  метаданные не читает — это следующий слой (policy + `FunctionInvoker`).

## Уточнения v0.15: ToolCatalog и approval-gate

- **Каталог инструментов.** `ToolCatalog` индексирует `AgentTool` по имени
  (дубли отклоняются), даёт `Groups`, `Find`, `Search(query, group, tag,
  includeDestructive)`, `ToAITools(names)` и `InvokeAsync(name, args)`;
  `FromObject` объединяет discovery + политику одобрения.
- **Approval-политика.** `IToolApprovalPolicy` (и синхронный
  `DelegateToolApprovalPolicy`) вызывается только для инструментов с
  `RequiresApproval` или `Destructive`; отказ → `ToolApprovalDeniedException`
  без вызова инструмента. Gate подключён и в `ToolCatalog.InvokeAsync`, и в
  `AgentChat.WithTools(policy, tools)` через
  `FunctionInvokingChatClient.FunctionInvoker` (обёртка над вызовом функции).
- **Наблюдаемость инструментов.** `AgentTool.InvokeAsync` открывает активность
  `reactifact.tool` в общем `ReactifactTelemetry.Source` с тегами
  `reactifact.tool.name/group/destructive/requires_approval/succeeded`,
  error-статусом при исключении и стандартной длительностью активности.
  `RunTrace` по-прежнему содержит только спаны узлов; маппинг tool-активностей
  в `RunTrace` и пауза Flow через `PendingQuestion` — следующие шаги.

## Уточнения v0.16: per-run ResourcesFactory

- **Ресурсы на запуск.** `RunConfig.ResourcesFactory` (`Func<ResourceContext,
  RuntimeResources>`) вызывается на каждый `RunAsync`; `ResourceContext`
  (`SessionId`, `Request`, `Tick`) передаётся из `Application.WithResourceContext`.
  Созданные ресурсы используются эффективным провайдером запуска и
  закрываются `DisposeAsync` в `finally` (включая fail-loud ошибки). Без
  фабрики сохраняется прежняя логика: `context.Resources ?? application resources`.
- **Override поверх фабрики.** `Application.Override<T>` больше не подменяет
  только базовые ресурсы: приложение хранит список overrides, которые
  применяются к эффективным ресурсам каждого запуска (и к результату
  `ResourcesFactory`). Исходный `perRun`-реестр владеет owned-ресурсами и
  закрывается после запуска; override-копия владение не забирает.
  `WithResourceContext`/`WithResources`/`WithServices` возвращают копии
  приложения.
- **Runtime использует эффективные ресурсы.** `Runtime` берёт переданный
  `Application` реестр (уже с учётом `context.Resources`/override/фабрики), а не
  перечитывает `context.Resources`, поэтому overrides и per-run ресурсы видны
  в `NodeContext.Resources`/`ctx.GetService<T>()`.

## Уточнения v0.17: tool-call спаны в RunTrace

- **`RunTrace.ToolCalls`.** Добавлен `ToolCallSpan` (`Sequence`, `Name`,
  `Group`, `Destructive`, `RequiresApproval`, `Succeeded`, `Error`,
  `DurationMs`), сериализуемый в JSON вместе с `RunTrace`. Секвенция
  назначается `TraceCollector` при записи, спаны сортируются по ней.
- **Ambient-контекст трассы.** `Runtime` открывает
  `ReactifactTelemetry.BeginTraceScope(state.Trace)` вокруг выполнения узла
  (`AsyncLocal`), поэтому tool-вызовы внутри узла (включая параллельные и
  асинхронные) попадают в трассу своего запуска. Публичный
  `ReactifactTelemetry.RecordToolCall(...)` — no-op вне трассируемого узла;
  ручные вызовы вне `RunAsync` не ломаются и ничего не пишут.
- **AI-пакет пишет спаны.** `AgentTool.InvokeAsync` измеряет длительность,
  пишет успех/ошибку в trace через `RecordToolCall` и по-прежнему создаёт
  активность `reactifact.tool`. Approval-отказ происходит до вызова
  инструмента и поэтому спана не создаёт (как и активности).

## Уточнения v0.18: LLM-спаны в RunTrace

- **`RunTrace.LlmCalls`.** `LlmCallSpan` (`Sequence`, `Model`,
  `PromptTokens`, `CompletionTokens`, `Succeeded`, `Error`, `DurationMs`)
  сериализуется вместе с `RunTrace`; `TraceCollector` назначает
  последовательность через `Interlocked` и сортирует вызовы.
- **Декоратор `TracingChatClient`.** `client.WithTracing()` возвращает
  `IChatClient`, измеряющий вызов, читающий `response.ModelId`/`Usage` и
  пишущий `ReactifactTelemetry.RecordLlmCall(...)` в ambient trace текущего
  узла. Дополнительно создаётся активность `reactifact.llm` с моделью и
  статусом. Стриминговый путь оборачивает enumerator и пишет спан один раз
  после завершения/ошибки (usage у стрима не собирается).
- **Границы.** Запись в trace идёт только при наличии активного
  трассируемого узла (`Traces = true`); вне запуска декоратор работает как
  обычный клиент. Токены берутся из `ChatResponse.Usage` провайдера (если
  провайдер их вернул), никаких собственных оценок нет.

## Уточнения v0.19: UI, HTTP-чат и провайдеры

- **Встроенный дашборд `/ui`.** `ReactifactApiOptions.EnableUi` (по умолчанию
  true) монтирует `GET /ui`: одностраничный HTML/CSS/JS без внешних CDN,
  читает `/traces` и `/contracts` и показывает трейсы (включая `spans`,
  `toolCalls`, `llmCalls`) и wiring. Это тонкий адаптер над уже существующими
  JSON-эндпоинтами.
- **Сессионный HTTP-чат.** `MapReactifactChat(application, options)` добавляет
  `POST /chat` и `GET /chat/history/{sessionId}`: контекст сессии хранится в
  `ISessionStore`, новая реплика создаёт сид через `SeedFactory`, при
  `PendingQuestion` вызывается `PendingAnswerFactory(message, answerTypeId)`
  (null — продолжать ждать), затем `application.RunAsync`, сохранение сессии и
  ответ `{sessionId, reply, waiting, pendingQuestion, hash, outcome}`.
- **Провайдер.** `OpenAICompatibleChatClient(HttpClient, model, baseUrl, apiKey?)`
  реализует `IChatClient` через `POST /chat/completions`: messages, temperature,
  max_tokens, Bearer-ключ, разбор `choices[0].message.content`, `model`,
  `usage.prompt/completion_tokens`, ошибки HTTP с телом. Tool-calling и
  потоковый ответ провайдера не поддерживаются (явный `NotSupportedException`
  при `ChatOptions.Tools`, streaming — обёртка над одиночным ответом); для
  полноценных провайдеров остаются пакеты `Microsoft.Extensions.AI`.

## Уточнения v0.20: собственный AI-слой и ToolLoop

- **Свои AI-контракты.** В `Reactifact.AI/Own` добавлены `ILLMProvider`,
  `LLMRequest`/`LLMResponse`, `LLMMessage` (роли System/User/Assistant/Tool,
  tool-call и tool-result блоки), `LLMToolCall`, `LLMUsage`, `LLMStreamEvent`,
  `LLMTool` (явная JSON-схема, raw-JSON handler, метаданные
  Destructive/RequiresApproval/Group/Tags), `FakeLLMProvider`. Типы не зависят
  от `Microsoft.Extensions.AI`.
- **Свой `ToolLoop`.** Цикл model → tools → model с лимитами
  `MaxIterations`/`MaxToolCalls`; ошибки инструмента и неизвестный инструмент
  возвращаются модели как tool-result `error: ...`. LLM- и tool-вызовы пишут
  `RunTrace.LlmCalls`/`RunTrace.ToolCalls` и активности `reactifact.llm`/
  `reactifact.tool`.
- **HITL-пауза и resume.** `IToolApprovalGate` возвращает
  `Approved/Denied/Pending`; при `Pending` (или отсутствии gate для
  approval-инструмента) цикл останавливается со статусом
  `WaitingForApproval` и сериализуемым `ToolLoopState` (`Messages`,
  `PendingCall`, `PendingRemaining`, `Iterations`, `ToolCallsExecuted`).
  `ResumeAsync` продолжает с pending-вызова: `Approved` исполняет, `Denied`
  отдаёт модели `approval denied`, `Pending` оставляет паузу. Это база для
  Flow-рецепта с `PendingQuestion` и HTTP-чата.
- **Границы шага.** Старые `AgentTool`/`ToolCatalog`/`AgentChat`/`TracingChatClient`
  ещё используют `Microsoft.Extensions.AI`; их перевод на собственный слой и
  провайдеры (OpenAI-compatible с tools/streaming и др.) — следующий шаг.

## Уточнения v0.21: надёжность outbox

- **Ретраи и бэкофф.** `OutboxRetryPolicy` (`MaxAttempts`, `InitialDelay`,
  `BackoffMultiplier`) задаёт число попыток и экспоненциальную задержку;
  `RunConfig.OutboxRetry` и `RunConfig.OnDispatchError` пробрасываются в
  `TurnState`. Промежуточные ошибки коммитятся как `Pending` с `Attempts + 1`
  и `Error`, после последней попытки — `Failed`, best-effort callback
  `OnDispatchError(action, exception)`, затем исходное исключение.
- **Типизированный payload.** `PendingAction.PayloadType` хранит стабильный
  `ArtifactTypes.IdOf(typeof(T))`; `ContextSerializer` при восстановлении
  десериализует payload в исходный тип (если тип не зарегистрирован — явная
  `ContextSerializationException`). `Attempts` больше не `[JsonIgnore]`, входит
  в content hash и сохраняется между запусками (иначе обновления только
  `Attempts` при повторной ошибке не коммитились).
- **Границы.** Спанов outbox в `RunTrace` пока нет; ретраи выполняются внутри
  одного запуска синхронно (с `Task.Delay` между попытками), без фонового
  воркера/очереди.

## Уточнения v0.22: Flow-рецепт tool-агента и HITL через PendingQuestion

- **`Flow.Watch<T>`.** Новый trigger-порт наблюдает created/updated артефакты
  типа `T` вне списка входов потока (аналог Python `flow.watch`); нужен
  рецептам, которые возобновляются по артефактам, созданным bridge/другими
  узлами, а не по seed-входам.
- **Рецепт `AddToolAgent`.** Монтирует узел `{name}:tool` с типом выхода
  `ToolAgentReply`: вызывает `ToolLoop.RunAsync` с целью из
  `goal(source)` и системным промптом, а на `WaitingForApproval` сохраняет
  `ToolLoopState` JSON в `PendingQuestion.Notes["toolLoopState"]` (плюс
  `agent`/`sourceId`/`tool`/`toolCallId`), создаёт вопрос через
  `ctx.Effects.Create(question, deterministicId)` с answer type
  `ToolApprovalAnswer` и возвращает `NodeOutput.None`.
- **Возобновление.** `ToolApprovalAnswer(answerId)` от bridge-а
  (`answer:{questionId}`) будит узел через watch-порт; из id выводится
  question, из notes — сохранённый `ToolLoopState`; вызывается
  `ToolLoop.ResumeAsync(..., Approved|Denied)` и цикл продолжается (следующая
  пауза создаёт новый вопрос, завершение отдаёт `ToolAgentReply`). Ответ
  `Approved=false` даёт модели tool-result `approval denied` без исполнения.
  `Hitl=false` запрещает approval-инструменты без вопроса (или использует
  переданный `ApprovalGate`). `MapReactifactChat` работает end-to-end:
  `PendingAnswerFactory` создаёт `ToolApprovalAnswer` из сообщения чата.
- **Границы.** Один источник на узел (`TSource`), без `finish`-колбэка внутри
  рецепта — финальный узел добавляется пользователем; `ToolAgentReply`
  возвращается и при `MaxIterationsExceeded`/`MaxToolCallsExceeded` (статус
  доступен вызывающему).

## Уточнения v0.23: собственные провайдеры и опциональный мост Microsoft

- **Границы пакетов.** `Microsoft.Extensions.AI` исключён из `Reactifact.AI`:
  `FakeChatClient`, `ReplayChatClient`, `TracingChatClient`,
  `OpenAICompatibleChatClient`, `AgentChat`, `AgentTools`, `AgentTool`,
  `ToolCatalog`, `IToolApprovalPolicy`/`DelegateToolApprovalPolicy` перенесены
  в новый опциональный проект `Reactifact.AI.Microsoft` (namespace
  `Reactifact.AI` сохранён). Основной `Reactifact.AI` зависит только от ядра
  и собственного `HttpClient`/`System.Text.Json`.
- **Свои инструменты.** `LLMTools.FromObject`/`Function` строят JSON-схему из
  параметров (исключая `[Injected]`), поддерживают default-значения,
  вложенные объекты, коллекции и enum; `LLMToolCatalog` даёт
  `Search/Groups/Find/Select/InvokeAsync` с `IToolApprovalGate` и
  телеметрией; `LLMChat.AskAsync` — тонкий helper поверх `ILLMProvider`.
- **Трассировка.** `TracingLLMProvider`/`WithTracing()` пишет
  `RunTrace.LlmCalls` и активность `reactifact.llm` для complete/stream;
  `ToolLoop` не дублирует LLM-спан, если провайдер уже обёрнут.
- **Провайдеры.** Реализованы `OpenAICompatibleLLMProvider` (chat/completions,
  tools, SSE streaming, `stream_options.include_usage`),
  `AnthropicLLMProvider` (messages, tool_use/tool_result, SSE),
  `GeminiLLMProvider` (generateContent/streamGenerateContent SSE, function
  calls) и `OllamaLLMProvider` (/api/chat, NDJSON streaming, tools). Ошибки
  HTTP/JSON нормализованы в `LLMProviderException` (`StatusCode`, `Retryable`,
  `ResponseBody`); HTTP-тела провайдеров тестируются через mock handler.
- **Границы.** Провайдеры не делают retry/backoff/timeout сами (это уровень
  потребителя/ToolLoop), structured output пока не выделен; Anthropic
  последовательные tool-result отправляются отдельными user-сообщениями (без
  склейки).

## Уточнения v0.24: порт support-примера, веб-чат и `ChatReply.Data`

- **`ChatReply.Data`.** `ReactifactChatOptions.DataFactory` проецирует
  `RunResult` в JSON-сериализуемый объект состояния для UI; `ChatReply`
  получил необязательное поле `Data`. Это позволяет чат-адаптеру отдавать
  доменные подробности (сумма, order id, citations, история сообщений) без
  изменения базового контракта `reply/waiting/pendingQuestion/hash`.
- **`examples/Reactifact.Support`.** Порт Python support-примера на C#:
  `Question → lookup-order (@tool fetch_order через `LLMTools`/`LLMToolCatalog`)
  + retrieve-policy → Join → decide → reply | PendingQuestion(Approval) →
  ApprovalDecision → finalize`. Возврат считается детерминированно в коде;
  LLM опционален, перефразирует ответ и откатывается к базовому тексту, если
  потерял order id или точную сумму. Менеджерский approval хранится в
  `PendingQuestion.Notes`, ответ приходит как `ApprovalDecision` и
  парсится `SupportChat.PendingAnswer` (yes/approve/ok vs no/deny/reject).
- **Веб-чат.** `SupportServer.BuildWebApplication` монтирует `MapReactifact` +
  `MapReactifactChat`, статический `web/index.html` (тёмный чат с примерами,
  approval-карточкой, decision context и ссылкой на `/ui`), `/health`, `/traces`,
  `/contracts/mermaid`. UI работает через JSON `POST /chat` и
  `GET /chat/history/{sid}` (без SSE-контракта `/api/chat/stream`, как в
  Python-версии).
- **DevOps web-чат.** `examples/Reactifact.DevOps` получил `DevOpsServer`/
  `DevOpsChat` и `web/index.html`: тот же `devops-assistant` flow монтируется
  в `MapReactifactChat`, а `ChatReply.Data` отдаёт `domain`/`summary`/`evidence`
  и историю сообщений. Все ассеты примеров выводятся в отдельные подпапки
  (`support-web/`, `devops-web/`), чтобы не конфликтовать в output тестов.
- **Границы.** Порт покрывает domain-flow, CLI и веб-чаты support и базового
  devops; полный набор Python-примеров (`repair`, `knowledge`,
  `knowledge_formats`, `forklab`, `workspaces`, ...), расширение devops до
  LLM-tools/clarify-HITL и общий SSE-контракт чата остаются в дорожной карте.

## Уточнения v0.25: LLMSpec, EmbeddingSpec, DotEnv и агентный DevOps

- **`LLMSpec` / `EmbeddingSpec`.** Декларативные спецификации в стиле Python
  `LLMSpec`/`EmbeddingSpec`: `FromMapping` (алиасы `model_name`/`api_token`/
  `timeout_seconds`), `FromEnvironment` с префиксами
  `REACTIFACT_LLM_`/`REACTIFACT_EMBEDDING_`, `DetectEnvironment` для
  `OPENROUTER_*` → `OPENAI_*` → `AI_*`, `Build`/`BuildRequired`/`Describe`,
  `ProviderConfigException` и `ProviderErrorReasons`
  (`missing_key`/`missing_base_url`/`unknown_provider`/`build_error`).
  Таблица профилей задаёт default base URL/model/env-переменные для
  OpenRouter, OpenAI, DeepSeek, Groq, Mistral, Together, Fireworks, Cerebras,
  Qwen, NVIDIA, Perplexity, xAI, Z.ai, GitHub Models, Anthropic, Gemini,
  Ollama; алиасы `compatible/custom/local/vllm/lmstudio` требуют только
  `base_url` (+ ключ или `AllowAnonymous`).
- **Resilience и HTTP-опции.** `ResilientLLMProvider`/`ResilientEmbedder`
  применяют timeout, retry с экспоненциальным backoff для retryable
  `429/5xx`/сетевых ошибок и pacing `min_interval`. `LLMHttpOptions`
  прокидывает `ExtraHeaders`, `ExtraBody`, `AuthHeader/AuthScheme/RawKey`;
  OpenRouter профиль по умолчанию добавляет `reasoning.enabled=false`.
  `AnthropicLLMProvider`/`GeminiLLMProvider` нормализуют `/v1`/`/v1beta`.
- **`.env` и appsettings.** `DotEnv.Load` — встроенный парсер без NuGet,
  не перезаписывает существующие env, ищет файл вверх от cwd и каталога
  приложения. `SupportServer`/`DevOpsServer` вызывают `DotEnv.Load()`,
  читают секцию `Reactifact:AI` из `appsettings.json` (пример
  `appsettings.example.json`) и выбирают приоритет env/`.env` → config →
  дефолты. `.env` остаётся вне git.
- **Эмбеддинги.** Добавлены `IEmbedder`, `EmbeddingRequest/Response/Usage`,
  `OpenAICompatibleEmbedder` (`POST /embeddings`, сортировка по `index`,
  usage) и `EmbeddingSpec`; поверх — `ResilientEmbedder`.
- **DevOps LLM-агент.** При наличии провайдера `DevOpsFlow.BuildAgentApplication`
  собирает `AddToolAgent` с `LLMTools.FromObject` для `K8sTools`/`GitLabTools`/
  `AnsibleTools`; `CancellationToken` больше не попадает в JSON-схему
  инструментов. `kubectl_restart` (`Destructive` + `RequiresApproval`)
  останавливает Flow через `PendingQuestion` с answer type `ToolApprovalAnswer`;
  `DevOpsChat.PendingAnswer` парсит yes/no и продолжает цикл. Без провайдера
  сохраняется детерминированный routing-fallback.
- **Границы.** Proxy (`*_PROXY`), structured-output контракт, векторный
  retrieval, MCP и SSE-контракт `/api/chat/stream` пока не реализованы;
  `appsettings.json` маппится в примерах (без отдельного пакета конфигурации
  в AI-ядре).

## Уточнения v0.26: Progress, SSE-статусы и богатый trace-дашборд

- **`Progress`.** В `NodeContext` добавлен `Progress(message, kind?, data?)` —
  эфемерный канал статусов, не попадающий в `Context`. `ProgressKind`
  расширен значениями `Status`/`Agent`/`Tool` (в JSON/Sse мапятся в
  `status`/`agent`/`tool`, существующие lifecycle-события — в snake_case),
  `ProgressEvent` получил `Data`. `SupportFlow` и `DevOpsFlow` объявляют
  человекочитаемые статусы («Looking up the order…», «Searching the refund
  policy…», «Waiting for manager approval…», «Investigating Kubernetes…» и
  т.д.), а `ToolLoop`/`AddToolAgent` публикуют `Thinking…`, `Running tool
  '<name>'…`, `Waiting for approval: <name>`, `Resuming tool '<name>'…`.
- **`POST /chat/stream`.** Новый SSE-эндпоинт поверх `MapReactifactChat`:
  передаёт `ProgressEvent` как `event: status` с `{kind,message,node,generation,data}`,
  затем финальный `event: message` с `ChatReply` (или `event: error`).
  Сессия сохраняется так же, как в `POST /chat`.
- **Интерактивные UI.** `Reactifact.Support` и `Reactifact.DevOps` переведены
  на `/chat/stream`: показывают spinner-статусы работы агента/инструментов,
  approval-карточку Approve/Deny; DevOps UI рендерит ожидание approval.
- **Trace UI.** `DashboardHtml` переписан: список трейсов с поиском и
  бейджами outcome, карточки метрик (duration/runs/errors/tools/llm/tokens),
  timeline спанов по генерациям, таблицы/панели spans, tool calls, LLM calls,
  raw JSON, auto-refresh, copy hash, Contracts-вкладка с wiring JSON и
  Mermaid. Без внешних CDN/ассетов.
- **Границы.** Это не Python `TraceColumn`-конфигурация и не `/api/runs/{sid}`
  + `/api/chat/stream`; пока фиксированный набор метрик/панелей и путь
  `/chat/stream`.

## Уточнения v0.27: Progress из доменных функций

- **`NodeContext.AsProgress(kind?, data?)`.** Возвращает синхронный
  `IProgress<string>`, который пересылает каждый `Report(message)` в
  `ctx.Progress(message, kind, data)` (с тем же узлом/generation). Доменная
  функция или сервис принимает стандартный `IProgress<string>? progress = null`
  и не зависит от Reactifact; узел Flow просто передаёт `AsProgress`. Это
  позволяет публиковать сколько угодно статусов по ходу работы без ambient
  состояния и без `SynchronizationContext`.
- **DevOpsDomain.** `InvestigateK8sAsync`/`InvestigateGitLabAsync`/
  `InvestigateAnsibleAsync` получили необязательный `IProgress<string>?` и
  сообщают несколько шагов (`Connecting…`, `Listing/Reading…`,
  `Analyzing/Summarizing…`); `DevOpsFlow` передаёт `ctx.AsProgress(ProgressKind.Agent)`.
  В `/chat/stream` они приходят как `event: status` с `kind=agent`.
- **Границы.** Прогресс остаётся эфемерным (не коммитится); для сохраняемых
  статусов по-прежнему нужны артефакты/`StatusState`. Нет ambient-инъекции
  `Progress` в произвольные сервисы (только явный параметр/адаптер).

## Уточнения v0.28: `NodeContext<TOut>`, `Ask`, `Outbox` и method group

- **`NodeContext<TOut>`.** `flow.Node<TOut>`/`FlowStage.Node<TOut>` передают
  типизированный контекст (наследник `NodeContext`), поэтому `ctx.Ask<TAnswer>`
  и `ctx.None` возвращают `NodeOutput<TOut>`; в одной лямбде/методе можно
  смешивать `return new Reply(...)` и `return ctx.Ask<ApprovalDecision>(...)`.
  Старые helper-методы с параметром `NodeContext` и возвратом
  `NodeOutput<TOut>` совместимы за счёт контравариантности `Func`.
- **`Ask<TAnswer>`.** Создаёт `PendingQuestion` через `Effects` с
  `AnswerTypeId = IdOf<TAnswer>()`, детерминированным/явным id и возвращает
  `NodeOutput<TOut>.None`; тип ответа не связан с типом выхода узла.
- **`Outbox<TPayload>`.** Создаёт idempotent `PendingAction` через
  `Effects.CreateOnce` (`action:{key}`); шаг может продолжить и вернуть Reply.
- **Удобные writes.** `Create/Update/Delete/Link/Unlink` делегируют в
  `Effects`, `Output`/`None` возвращают typed-результат. Ограничение
  `ValidateType` сохранено: обычные artifact-записи должны совпадать с
  `TOut`, кроме `PendingQuestion`/`PendingAction`/`Deletion`.
- **Паритет.** `SupportFlow.ReplyStep` переведён на `ctx.Ask<ApprovalDecision>`
  вместо ручного `Effects.Create(question)` и `NodeOutput<Reply>.None`;
  `NodeOutput.Human<T>`/`Outbox<T>` оставлены для совместимости. Тесты
  проверяют method group `NodeContext<Answer>` с ветками `Ask<Other>`/`new Answer`
  и `Outbox + Create + Link + Reply` в одном узле.
- **Границы.** Автоматическая инъекция параметров доменного метода по
  аннотациям (Python `progress: Progress`) по-прежнему требует source
  generator/adapter; `Resume` как node-effect пока не добавлен.

## Уточнения v0.29: reflection-биндер `[Node]`-методов

- **Два способа в одном `flow.Node`.** Остаётся явный `NodeContext<TOut>`-путь
  (лямбда/method group) и добавлен overload `Node<TOut>(name, Delegate, ...)`
  / `Node<TOut>(Delegate, ..., name?)`. C# overload resolution выбирает
  типизированный `Func<NodeContext<TOut>, ...>` для методов с `NodeContext`,
  а Delegate-ветку — для доменных сигнатур. `[Node]` — маркер без аргументов;
  имя берётся из аргумента `name` или из имени метода.
- **Авто-биндинг.** `NodeMethodBinder` (reflection) строит план параметров:
  входы по имени/`[FromInput]` (`Artifact<T>`, payload `T`, many
  `IReadOnlyList<...>`), `[FromService]`/любой сервис из `RuntimeResources`,
  `Progress`, `Outbox`, `Human<TOut>`, `NodeContext`/`NodeContext<TOut>`,
  `IReadOnlyContext`, `RuntimeResources`, `ArtifactEvent`, `IProgress<string>`,
  `CancellationToken`; optional-параметры получают дефолт/`null`. Результат
  `T`/`Task<T>`/`ValueTask<T>` оборачивается в `NodeOutput<T>`, `NodeOutput<T>`
  и `void`/`Task` поддерживаются напрямую.
- **Интерактивные коллабораторы.** `Human<TOut>.Ask<TAnswer>` возвращает
  `NodeOutput<TOut>.None`, `Outbox.Enqueue` пишет `PendingAction` через
  `Effects.CreateOnce` без остановки узла; `Progress.Report` форвардит в
  `ctx.Progress`.
- **Пример и ограничения.** `DevOpsFlow` route-узел переведён на `[Node]`
  `RouteStep(UserRequest request, Progress progress)`. Пока reflection:
  регистрация валидирует generic/by-ref/return type и ловит `[FromInput]`
  на отсутствующий binding; invocation использует `MethodInfo.Invoke`;
  trimming/AOT и compile-time проверки — задача будущего source generator.

## Уточнения v0.30: nullable-возврат `[Node]`-методов без `NodeOutput`

- **`T?`/`Task<T?>`/`ValueTask<T?>`.** `NodeMethodBinder` принимает nullable
  payload-тип возврата: `null` конвертируется в `NodeOutput<TOut>.None`,
  ненулевое значение — в `NodeOutput.Create`. Поддерживаются и nullable
  value-типы (`Task<int?>`/`int?`).
- **`Ask` без `NodeOutput` в сигнатуре.** В методе с `Task<Answer?>` можно
  вызвать инжектированный `Human<Answer>.Ask<ApprovalDecision>(...)` как
  effect (вопрос попадёт в `Effects`) и вернуть `null`; `NodeOutput<T>`
  остаётся внутренним/низкоуровневым типом и опциональным advanced-результатом.
- **Границы.** `null` без предварительного `Ask`/эффектов — валидный `None`
  (узел не создаёт payload); различать «намеренный None» и «забыл вернуть
  значение» компилятор C# не может, поэтому для строгой типизации остаётся
  `Task<NodeOutput<T>>`.

## Уточнения v0.31: source generator для `[Node]`

- **Проект `Reactifact.Generators`.** Roslyn incremental source generator на
  `[Node]`-методах генерирует типизированный delegate и binder-фабрику,
  регистрирует `MethodInfo -> NodeBinderFactory` через module initializer в
  `NodeMethodRegistry`. `Flow.Node`/`FlowStage.Node` сначала ищут
  сгенерированный binder, иначе используют reflection-биндер.
- **Что генерируется.** Входы (`Artifact<T>`, payload, `IReadOnlyList<...>`),
  `[FromInput]` (отсутствующий binding валидируется при регистрации через
  `RequireInputKey`), `[FromService]`/сервисы, `Progress`, `Outbox`,
  `Human<TOut>`, `NodeContext<TOut>`/`NodeContext`, `IReadOnlyContext`,
  `RuntimeResources`, `ArtifactEvent`, `IProgress<string>`, `CancellationToken`;
  возврат `T`/`T?`/`NodeOutput<T>` в sync/`Task`/`ValueTask`, включая
  nullable value-типы. Сгенерированный код использует `MethodInfo.CreateDelegate`
  один раз и прямой typed-вызов (без reflection invocation на каждый запуск).
- **Fallback и границы.** Недоступные типы сигнатуры (private nested types,
  generic methods/containing types), `void`/`Task` без payload, base
  `NodeOutput`, non-null default values и прочие не поддержанные формы
  пропускаются генератором и обрабатываются reflection-биндером. Диагностик
  компилятора для таких пропусков пока нет; analyzer для `[Tool]` — следующий
  шаг.

## Уточнения v0.32: Chat engine и канонический web-контракт

- **`Chat`/`ChatConfig`.** В ядре `Reactifact` добавлен `Chat`: `StreamAsync`
  (`ChatEvent`: `Session` → `Status`/`Tool`… → `Message(ChatTurnResult)`),
  `InvokeAsync`, `HistoryAsync`, `DeleteSessionAsync`/`DeleteSession`.
  Движок поверх `Application`/`ISessionStore`: загружает сессию, возобновляет
  `PendingQuestion` через `PendingAnswerFactory`, иначе создаёт seed через
  `SeedFactory(message, sessionId)`, запускает `Application.RunAsync` с
  `IProgress<ProgressEvent>`, сохраняет контекст, проецирует `DataFactory`/
  `ReplyFactory`; ошибки turn-а деградируют в `FallbackReply` с `Data["error"]`.
  Per-session `SemaphoreSlim` сериализует конкурентные ходы одной сессии.
  Имя `ChatConfig` выбрано вместо `ChatOptions`, чтобы не конфликтовать с
  `Microsoft.Extensions.AI.ChatOptions`.
- **History.** `HistoryAsync` возвращает `HistoryFactory(context)`, либо
  default-проекцию: `messages` (`user` для seed-типа, `assistant` для
  остальных артефактов), `artifacts` (id/type/version/sha256/data),
  `waiting`, `pendingQuestion`, `hash`.
- **HTTP.** `MapReactifactChat` переведён на общий `Chat` engine; добавлены
  canonical `POST /api/chat/stream` (`session`/`status`/`tool`/`message`/`error`,
  тело `{message, session_id?}`), `POST /api/chat`, `GET/DELETE /api/runs/{sid}`
  (+ `/runs/{sid}`); legacy `/chat`, `/chat/stream`, `/chat/history/{sid}`
  сохранены. Веб-UI `Support`/`DevOps` переключены на canonical stream/history.
- **Границы.** Нет полного Python `ChatMemory`/transcript/hooks и rich
  per-turn request/invocation hooks; default history — эвристика по типам
  артефактов (для доменных примеров задаётся `HistoryFactory`); нет
  `POST /api/chat/clear` и heartbeat `: ping`.

## Уточнения v0.33: ChatMemory и ChatTranscript

- **`ChatMemory`.** Политика памяти для `Chat`: `MessageTypes`, `Keep`,
  `Summarize(resources, previousDigest, stale, ct)`, `BuildSummary`, `DigestId`.
  Применяется после `Application.RunAsync` до сохранения сессии: артефакты
  message-типов сверх `Keep` удаляются патчем с автором `chat-memory`; при
  `Summarize` создаётся/обновляется digest-артефакт (`ChatDigest(text)` по
  умолчанию), предыдущий digest передаётся в callback. Валидация выполняется
  в конструкторе `Chat`.
- **`ChatTranscript`/`ChatTranscriptMessage`.** Реконструкция сообщений из
  `IReadOnlyContext` по текстовым артефактам (seed-тип → user, остальные →
  assistant) с добавлением pending-вопроса (`waiting:true`, `QuestionId`);
  `ToState()` отдаёт JSON-словарь. Default history `Chat.HistoryAsync` теперь
  использует `ChatTranscript`.
- **Границы.** Нет `compact_commits` (сжатия commit-лога) и полноценных
  Python `ChatMemory.from_transcript`/rollup-транскрипта; `Summarize` получает
  `Application.Resources` (не per-turn resources); prune удаляет артефакты
  из истории без отдельного archive-store.

## Уточнения v0.34: базовые recipes structured LLM и approval

- **`PromptTemplate`.** `{name}`/`{name:format}`/`{{`/`}}` (InvariantCulture),
  рендер из `IReadOnlyDictionary<string,object?>` или публичных свойств
  объекта (case-insensitive); отсутствующий placeholder —
  `KeyNotFoundException`, кривой синтаксис — `FormatException`.
- **`StructuredLLM`.** `CompleteAsync<T>` добавляет в system prompt JSON-schema
  типа (`LLMToolSchema.BuildTypeSchema`), инструкцию «только JSON», вырезает
  markdown-fence и парсит `JsonDefaults.Options`; до `maxAttempts` повторов,
  затем `LLMStructuredOutputException(RawText)`. Каждый вызов идёт через
  `provider.WithTracing()`, поэтому попадает в `RunTrace.LlmCalls`; temperature
  по умолчанию 0.
- **`AddLLMStep<TInput,TOut>`.** Рецепт-узел Flow: берёт `ILLMProvider` из
  `RuntimeResources`, рендерит prompt из входа (функция/шаблон/ToString),
  публикует `ProgressKind.Agent`, возвращает typed `TOut`; настройки в
  `LLMStepOptions`.
- **`ApprovalInterpreter`.** Детерминированный разбор yes/approve/ok/confirm
  vs no/deny/reject/decline (+ русские формы) с проверкой границ слов;
  возвращает `ApprovalInterpretation(Approved?, Reason, PolicyHash)`, неясный
  ответ — `NeedsClarification`. Хеш — `Hashing.ShortHash(policy)`.
- **Границы.** Нет conversation/turn hooks, full approval recipes
  (`add_approval_gate`/clarifier с LLM-fallback), `router`/`supervisor`,
  `map_reduce`/`reflection`/`plan_execute`/`swarm` и `search`/`materialize_doc`;
  schema для `StructuredLLM` базовая (как у tools, без `oneOf`/`anyOf`).

## Уточнения v0.35: Python-паритет dashboard и расширенный трейсинг

- **Шаблоны — файлы, а не C#-строки.** `Reactifact.AspNetCore/templates/`
  содержит скопированные Python-шаблоны `ui.html` (`traces.html`),
  `ui_run.html` (`trace_run.html`), `sessions.html`, `session.html`,
  `hitl.html`, `contracts.html`, `app.css` и `favicon.svg`. `HtmlTemplates`
  читает embedded resources и подставляет как `{{key}}`, так и legacy
  `__KEY__`; при заданном `TemplateDirectory` файлы из каталога имеют
  приоритет, остальное падает на встроенные копии.
- **UI API повторяет Python-контракт.** Шаблоны работают через `/api/ui/*`:
  список/детали трейсов с фильтрами, сортировкой и пагинацией, теги/заметки,
  экспорт JSON/JSONL, сессии и timeline, HITL inbox, artifact history,
  compare, diagram и delete. Компактные C#-эндпоинты `/api/traces*` остались
  для обратной совместимости; `/traces`, `/sessions`, `/hitl` отдают shell и
  страницы шаблонов, `/traces/assets/*` — статику.
- **Трейсинг стал богаче.** `NodeSpan` получил `EventArtifactType/Id`,
  `Contract`, `WriteRefs` и `Relations`; `ArtifactRef` — `Version`, `OpType`
  и preview `Data`; `LlmCallSpan` — `Messages`, `AvailableTools`, `ToolCalls`,
  `Reasoning`; `ToolCallSpan` — `Arguments` и `Output`. Runtime записывает
  reads/writes с версиями/содержимым (preview до 4000 символов), provenance-
  рёбра, HITL question ids. Телеметрия и AI-провайдеры передают реальные
  сообщения/ответы/аргументы tools; Chat проставляет `SessionId` через
  `ResourceContext`.
- **Контракты.** HTML-страница `contracts.html` рендерится из `WiringReport`
  (overview, wiring-таблицы, дерево стадий/узлов, Mermaid flow/artifacts);
  JSON/Markdown/describe/mermaid сохранены. C#-модель wiring пока не содержит
  Python-полей вроде JSON-схем портов и описаний tool-контрактов.
- **Границы.** Теги/заметки и удаления трейсов в этом milestone живут в
  памяти router-а; SQLite persistence для annotations и полноценный
  `ContractReport` — следующие шаги. Шаблоны подключают Mermaid с CDN (при
  offline страница показывает исходник).

## Уточнения v0.36: tooling parity и trace-to-test

- **Typed lifecycle-события `ToolLoop`.** `Reactifact.AI` экспортирует
  `ToolLoopEvent` и типы `RoundStartedEvent`, `RoundEndedEvent`,
  `ToolCallsReadyEvent`, `TextDeltaEvent`, `ReasoningDeltaEvent`,
  `ToolCallDeltaEvent`, `ToolCallStartedEvent`, `ToolResultReadyEvent`,
  `ObservationsFoldedEvent`, `FinalAnswerEvent`; каждый умеет
  `ToPayload()`/`ToDictionary()`. `ToolLoopOptions.OnEvent` и
  `ToolLoop.RunEventsAsync` дают callback и live `IAsyncEnumerable`-поток без
  изменения прежних сигнатур `RunAsync`/`ResumeAsync`.
- **Наблюдения и бюджет.** `ToolObservation` хранит полный и model-facing
  output; `ToolLoopResult` получил `Observations`, `StopReason`, `BudgetSource`,
  `LastAssistantText`, `Error`, `ToolsUsed`. Добавлены `Stream`,
  `MaxObservationChars`, `KeepRecentObservations`,
  `FinalAnswerOnBudget` (`Always`/`Never`/`LastText`), `ToolSelector`,
  `CompactHistory`, `OnToolResult`. `AddToolAgent` пробрасывает новые
  настройки и отдаёт `ToolAgentReply.Observations/StopReason/BudgetSource`.
- **Политики.** `IToolPolicy`, `ToolPolicyAction`, `ToolPolicyDecision`,
  `DefaultToolPolicy` (approval для destructive/requires-approval, optional
  authorize callback) и `GuardTool` блокируют вызов до approval-gate и
  исполнения; модель получает `TOOL_BLOCKED: ...` наблюдение.
- **ObservationStore и TraceScenario.** `IObservationStore`,
  `InMemoryObservationStore`, `ObservationStoreCompactor` заменяют старые
  tool-сообщения на `obs://<id> — <summary>`, а `ObservationToolFactory`
  создаёт paginated `read_observation`. `TraceScenario.FromTrace`/`Save`/`Load`/
  `VerifyAsync` и `ScenarioLab.FromTrace` собирают regression-сценарий из
  `RunTrace` (inferred seeds из внешних reads, явный `seed=`, drift-check
  outcome/agents/tools).
- **Provider parity.** `LLMResponse.Reasoning` и `LLMStreamEvent.Reasoning`
  отделяют reasoning/thinking от ответа (OpenAI `reasoning_content`/
  `reasoning`, Anthropic `thinking`, Gemini `thought`); `LLMRequest.ResponseFormat`
  мапится нативно в OpenAI-compatible, Anthropic (forced `tool_use`) и Gemini
  (`response_mime_type`/`responseSchema`); `StructuredLLM` отправляет
  `json_schema` response format. `FakeLLMProvider.StreamAsync` эмитит reasoning.
- **Границы.** MCP lifecycle, deferred tool groups/catalog built-ins,
  `retry_tool_errors`, fallback для tool-markup, budget по tokens/cost в
  `ToolLoop`, PostgreSQL schema и оставшиеся CLI-команды — следующие волны.
  Python-класс `ToolLoop` с override-хуками заменён статическим API +
  delegates в `ToolLoopOptions`; `final_answer_on_budget` по умолчанию
  `Always` (как в Python), поэтому после `MaxIterations`/бюджета tool-loop
  делает дополнительный plain-text вызов без tools.

## Уточнения v0.37: MCP-клиент, lazy catalog и ToolLoop hardening

- **`Reactifact.Mcp`.** Новый опциональный пакет: `McpClient` поверх
  `IMcpTransport` с `ConnectHttpAsync` (streamable HTTP, JSON и SSE-ответы,
  заголовки `Mcp-Session-Id`/`MCP-Protocol-Version`) и `ConnectStdioAsync`
  (newline-delimited JSON-RPC к дочернему процессу). Клиент лениво
  инициализируется (`initialize` + `notifications/initialized`), кэширует и
  обновляет `LLMTool`-обёртки (`Prefix`, `Destructive` из annotations),
  вызывает удалённые tools по исходному имени, поддерживает
  resources/templates/prompts и `AttachAsync` для reconnect.
- **Lazy `LLMToolCatalog`.** `DeferredToolGroup` + `LLMToolCatalog.Fork`,
  `LoadGroupAsync`, `VisibleTools`, `SearchResult`, `resolver` и built-ins
  `search_tools`/`invoke_tool`/`load_tools`; `ToolLoopOptions.Catalog`
  автоматически форкает состояние на запуск и показывает загруженные tools в
  следующем раунде.
- **ToolLoop hardening.** `RetryToolErrors`/`ToolRetryAttempts`/`ToolRetryDelay`,
  `RedactToolOutput`, `MandatoryTools` с напоминанием модели,
  `Fallback` для ответов, похожих на tool-markup (сырой markup не попадает в
  `FinalText`, `StopReason="fallback"`), `LLMToolCatalog.UnknownToolMessage`
  с похожими именами.
- **CLI.** `reactifact scenario --db <sqlite> [--run-id <id>] [--output <file>]`
  экспортирует `TraceScenario` из `SqliteTraceStore` (stdout или файл).
- **Границы.** MCP-сервер (`create_mcp_server` с пробросом Reactifact tools и
  context resources), OAuth token storage, PostgreSQL schema `reactifact`,
  HITL ledger и token/cost бюджеты в `ToolLoop` пока не портированы.
  `McpStdioTransport` рассчитан на newline-delimited JSON stdio-серверы и не
  проверяется live-процессом в тестах; HTTP-клиент проверен mock-транспортом.

## Уточнения v0.38: prompt masking и trace columns

- **Новый опциональный пакет `Reactifact.Masking`.** `MaskingLLM` оборачивает
  `ILLMProvider`: маскирует содержимое сообщений по ролям политики (system
  исключён по умолчанию), подставляет детерминированные placeholders
  `[[KIND:digest]]`/алиасы, восстанавливает их в `Content`, `Reasoning`,
  JSON structured output и потоковых чанках. `RegexDetector` покрывает
  email/SSN/IBAN/bearer/API-key и поддерживает кастомные patterns;
  `DictionaryDetector` ищет нормализованные n-граммы слов с алиасами и
  poison-on-failure; `MaskingPolicy` задаёт `Allow`/`Mask`/`Block` по kind и
  `MaxPlaceholders`; `PlaceholderCodec` использует HMAC-SHA256 + Base32,
  `MaskVault` — per-request reverse map, `StreamUnmasker` удерживает хвост
  токена между чанками. Ошибки fail-closed и не содержат исходных значений.
- **Trace columns.** В ядре добавлены `TraceColumn`, direction/scope/source/
  follow enum'ы и `TraceColumns.Chat()`; `ReactifactApiOptions.TraceColumns`
  передаёт колонки в `/api/columns` и `/api/ui/columns`, а значения
  возвращаются в `fields` списка/детали/экспорта трейсов. Извлекаются
  артефактные поля (agent/type/direction/op_types/event_artifact/index/
  scope run/session/related_run, dotted path) и timeline-пресеты
  user_message/assistant_message/hitl_question/hitl_answer.
- **UI.** Python-шаблон `traces.html` теперь получает непустой список колонок
  и показывает выбранные поля в таблице; `/api/columns` также обновлён.
- **Границы.** `DictionaryDetector(storage="sqlite")`, trace-redaction hook
  (`RegexRedactor` для исходящих трасс) и Python `MaskingLLM`-совместимый
  `aclose`/провайдер-специфичный `__getattr__` пока не портированы;
  dictionary detector в C# хранит термины в памяти.

## Уточнения v0.39: PostgreSQL stores и trace redaction

- **`Reactifact.Postgres`.** Новый опциональный пакет на Npgsql 11:
  `PostgresSessionStore` хранит JSONB-снимок `Context` в
  `reactifact_sessions(session_id, json, updated_at)`, `PostgresTraceStore`
  — JSONB-трассы в `reactifact_traces(seq, trace_id, json)` с сохранением
  порядка сохранения. Оба реализуют существующие синхронные
  `ISessionStore`/`ITraceStore`, создают схему/таблицы лениво и по умолчанию
  используют схему `reactifact` (как Python 0.46); `schema: "public"` или
  `schema: null` оставляет legacy/search_path-режим. Имя схемы валидируется
  как простой SQL-идентификатор, перед созданием пустой схемы проверяется
  наличие старых таблиц в `current_schema()` и бросается actionable ошибка.
  Интеграционный тест запускается при заданном `REACTIFACT_TEST_POSTGRES`.
- **Trace redaction.** `IRedactor`/`RegexRedactor`/`NoopRedactor` и
  `RuntimeResources.Redactor`: перед сохранением трассы редактируются только
  текстовые поля (`ArtifactRef.Data`, сообщения/ответ/reasoning/error
  LLM-вызовов, аргументы/результаты/ошибки tools), живой `Context` и
  персистентные сессии не меняются. Шаблоны по умолчанию — email, US SSN,
  IBAN, bearer-токены и API-ключи; замена `[REDACTED:<name>]`.
- **Границы.** C# Postgres stores хранят снимок/JSONB-трассу, без Python
  append-log compaction, отдельных `spans`/тегов/HITL-ledger таблиц и
  retention-политик; `PostgresTraceStore` не поддерживает серверный поиск —
  список читается и фильтруется в приложении. Masking `DictionaryDetector`
  остаётся in-memory.

## Уточнения v0.40: MCP-сервер и SQLite-словарь masking

- **`McpServer` в `Reactifact.Mcp`.** Транспорт-независимый JSON-RPC handler:
  `initialize` (capabilities tools/resources/prompts, serverInfo, instructions),
  `ping`, `tools/list` (inputSchema из `LLMTool.ParametersSchema`,
  `destructiveHint`), `tools/call` (текстовый контент, `isError` при исключении
  tool), `resources/templates/list` и `resources/read` для
  `context://artifacts/{artifact_type}` (JSON-массив активных артефактов типа)
  и `context://artifact/{artifact_id}`, `prompts/list`; `HandleJsonAsync` и
  `ServeStdioAsync` для newline-delimited JSON. Хост HTTP/stdio остаётся на
  стороне приложения, протокол и ресурсы общие.
- **`MaskStorage.Sqlite`.** `DictionaryDetector` получил storage/path,
  таблицу `terms(key, value, label)`, нормализацию/алиасы как в memory,
  транзакционный `Extend`, reopen с сохранением count и `Close`/`IDisposable`
  (пакет `Microsoft.Data.Sqlite`). Ошибка загрузки по-прежнему poison-ит
  detector.
- **Границы.** MCP-сервер не предоставляет prompts и не хостит HTTP/SSE
  endpoint сам по себе, OAuth token storage не портирован; Postgres stores
  остаются snapshot/JSONB без отдельных spans/tags/HITL/append-log и
  retention; token/cost бюджеты `ToolLoop` не добавлены.

## Уточнения v0.41: checkpoints и Postgres для сессий/трейсов

- **Checkpoints в ядре.** `ContextCheckpoint` проецирует `Commit` в
  read-only `id/version/parent_id/created_at/author/writes`;
  `Context.Checkpoints()`, `Context.Checkpoint(id|version)`,
  `Context.At(string commitId|ContextCheckpoint)` дают time-travel без
  изменения живого контекста. `SessionStoreExtensions` добавляет ко всем
  `ISessionStore` (InMemory/File/Sqlite/Postgres) `Checkpoints`, `LoadAt` и
  `Fork` (включая `atVersion`/`atCheckpoint` и `overwrite`), не меняя
  интерфейс хранилища. `ICheckpointStore` + `PostgresCheckpointStore`
  сохраняют единичный blob `Context` в `reactifact_checkpoints`.
- **Postgres sessions/traces.** `PostgresSessionStore` по-прежнему хранит
  полный JSONB-снимок, но теперь снимок содержит commits/versions и поэтому
  поддерживает checkpoints/fork через расширения. `PostgresTraceStore`
  получил `ITraceReviewStore`: durable теги (`reactifact_tags`),
  назначения/заметки (`reactifact_run_tags`), rename/color/delete и
  `Annotations`; UI `UiTraceService` автоматически использует этот store
  вместо in-memory состояния. Добавлен `maxTraces` retention при `Save`.
  Интеграционные тесты покрывают checkpoint store, теги и retention на
  живом PostgreSQL.
- **Границы.** Postgres session всё ещё пишет полный снимок на каждый `Save`
  (без append-log compaction), а trace store хранит трассу одним JSONB
  документом (без нормализованных `spans`/HITL ledger); `BranchStore` и
  `CheckpointBackend` для SQLite не выделены.

## Уточнения v0.42: append-log compaction Postgres-сессий

- **Snapshot + append-only log.** `PostgresSessionStore` теперь хранит
  base-снимок в `reactifact_sessions` и дельты в `reactifact_session_log`
  (`session_id`, `seq`, JSONB `entry`). После первого `Save` записываются
  только новые/изменённые артефакты, deleted snapshots, версии, коммиты,
  relations и текущая очередь events; `Load` детерминированно склеивает
  base + entries через `ContextSnapshot` и `ContextSerializer.FromSnapshot`.
- **Атомарная компакция и rollback.** При `context.Version < base.Version`
  (rollback) или достижении `compactEvery` (по умолчанию 100, `null`
  отключает) base-снимок перезаписывается и лог очищается в одной транзакции;
  `Delete` удаляет и лог, и сессию. `Checkpoints`/`Fork` работают поверх
  восстановленного контекста.
- **Границы.** Postgres traces всё ещё хранят трассу JSONB-документом и
  `reactifact_traces` (без нормализованных `spans`/HITL ledger и серверных
  фильтров); append-log есть только у Postgres session store, не у SQLite.

## Уточнения v0.43: удаление старого `/ui` в пользу `/traces`

- **Один dashboard вместо двух.** Старый самодельный `dashboard.html` удалён из
  `Reactifact.AspNetCore`; `GET /ui` теперь отдаёт редирект на
  `<prefix>/traces` (Python-паритетные `traces.html`/`trace_run.html`).
  `ReactifactApiOptions.EnableUi` удалён; опция `TemplateDirectory` и
  `TraceColumns` остаются.
- **Примеры ведут сразу в `/traces`.** `Reactifact.DevOps` и
  `Reactifact.Support` ссылаются на `/traces`, `/sessions`, `/hitl`;
  DevOps настраивает колонки `Domain`/`Summary`, Support — `TraceColumns.Chat()`.
  Старый `/ui` больше не является отдельным UI, только redirect для
  совместимости закладок.

## Уточнения v0.44: structured logging и ядро Knowledge

- **Логи — отдельный optional-пакет `Reactifact.Logging`.** Core зависит только
  от `Microsoft.Extensions.Logging.Abstractions`; `LogContext` (AsyncLocal)
  хранит корреляцию `run_id`/`session_id`/`generation`/`agent`/`request_id`.
  По умолчанию библиотека молчит (`NullLoggerFactory`), приложение включает
  логи через `ReactifactLogging.Configure(...)` или
  `builder.Logging.AddReactifactLogging(builder.Configuration)`. Поддержаны
  human/JSON-форматы, консоль, rolling-file sink, `Reactifact:Logging` в
  `appsettings.json` и env-оверрайды `REACTIFACT_LOG_*`. Пишутся метаданные,
  не тексты промптов/артефактов/аргументов tools.
- **Knowledge-слой разделён на пакеты.** `Reactifact.Knowledge` — линейный
  code-first pipeline (connector -> extract -> chunk -> embed -> index),
  connectors/extractors/chunkers/embedders/indexes/query (hybrid RRF, ACL,
  filters, per-document cap, MMR, rerank), JSON docstore и memory archive.
  `Reactifact.Knowledge.Sqlite` — SQLite index/docstore/archive. Тяжёлые
  форматы, облачные коннекторы, Postgres/pgvector и Qdrant/Chroma вынесены в
  следующие optional-пакеты, чтобы core оставался без тяжёлых зависимостей.

## Уточнения v0.45: Sources, Changes и порт knowledge-примеров

- **`Source`/`SourceRef` в core + `IndexSource` в Knowledge.** Поиск и
  материализация вынесены в `ISource`; `RuntimeResources.RegisterSource`
  хранит источники, `SourceSearch` делает fan-out/скоуп по owner_id.
  `FileSystemSource`/`CsvSource` сохраняют структуру CSV, `IndexSource`
  отдаёт chunk/section/document expansion и ACL/фильтры через pipeline.
  Retrieval-метрики (recall/precision/MRR/nDCG/hit-rate) и
  `KnowledgeEval.EvaluatePipelineAsync` добавлены в core/Knowledge.
- **`Changes` вместо `Effects` в примерах.** `[Node]`-методы получают
  инъектируемый `Changes` (аналог `Progress`) для нескольких артефактов и
  provenance-связей; `Changes` помечает операции как не ограниченные
  declared output типом узла, поэтому узел может вернуть типизированный
  payload напрямую (`Task<SearchDone>`), а side-артефакты создать через
  `changes.Create(...)`. Низкоуровневый `Effects` остаётся escape hatch с
  прежней проверкой типов. Для явного id/provenance и обновлений добавлены
  `Linked<T>`/`Updated<T>` (source generator и binder конвертируют их в
  `NodeOutput`), так что `NodeOutput` в прикладных `[Node]`-методах почти не
  нужен. Source generator и reflection binder поддерживают `Changes` как
  special parameter.
- **Порт примеров.** `examples/Reactifact.Knowledge` повторяет Python
  `examples/knowledge`: planner → fan-out по knowledge+CSV → evidence/claims
  → детерминированный расчёт 3580 → answer с provenance/skills; CLI chat/demo/eval.
  `examples/Reactifact.KnowledgeBase` повторяет `knowledge_base/build.py`
  (SQLite/JSON docstore, Hash/Provider embedder, кэш, hybrid query).
  Web-часть knowledge-примера портирована: `POST /api/chat/stream` (SSE с
  `sources`/`claims`/`calculations`), `/api/runs/{sid}`, `/traces` с колонками
  Question/Answer/Sources, `/contracts`, `/api/knowledge/status` (index count +
  docstore runs) и страницы `/` + `/knowledge/`.

## Альтернативы

- **Полный механический порт 1:1** (включая pydantic-подобную валидацию и
  рефлексию по сигнатурам) — отвергнут: хрупко в C#, теряет преимущества
  статической типизации и source generation.
- **Только библиотека примитивов без `Flow`** — отвергнут: теряется главная
  ценность — вывод исполнения из состояния артефактов и контракты графа.
