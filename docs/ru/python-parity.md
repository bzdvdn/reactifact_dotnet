# Соответствие Python

Reactifact для .NET — порт Python-фреймворка
[bzdvdn/reactifact](https://github.com/bzdvdn/reactifact). Он повторяет
семантику Python-runtime, используя идиоматичные C#/.NET-типы, анализаторы и
границы пакетов. Зафиксированная база upstream и статусы по областям — в
[матрице соответствия](parity-matrix.md) (ADR 0009).

## Таблица соответствий

| Python | .NET |
| --- | --- |
| `class Question(BaseModel)` | `record Question(...)` + `System.Text.Json` |
| `flow.input(Question)` | `flow.Input<Question>()` |
| `flow.node(fn, inputs={...})` | `flow.Node<TOut>("name", fn, Inputs.Of(...))`, `[Node]`-методы + source generator |
| `port.created/.updated/.changed/.deleted` | `.Created()`, `.Updated()`, `.Changed()`, `.Deleted()` |
| `port.readonly()/where()/debounce()/subclasses()` | `.Readonly()`, `.Where(...)`, `.Debounce()`, `.Subclasses()` |
| `T \| None` | `.Optional()` + `ctx.TryGet<T>(port)` |
| `list[Artifact[T]]` | `.Many()` + `ctx.GetAll<T>(port)` |
| `Linked(value, links=...)` | `Linked<T>` / `NodeOutput.Create(value, id, links)` |
| `Updated[T]`, `Human[T]`, `Outbox[T]`, `None` | `Updated<T>`, `NodeOutput.Human<T>`, `NodeOutput.Outbox<T>`, `NodeOutput<T>.None` |
| `effects.create/update/...` | фасад `Changes` или `ctx.Effects.*` |
| `flow.compile(config)` → `Application` | `flow.BuildApplication(config)` / `Compile().CreateApplication(config)` |
| `Scope(field, Model)` | `Scope.ByField("field").WithOwner<T>()` |
| `Branch`/`Merge` | `Context.Branch()`/`Merge(other, policy, resolvers)` |
| `PendingQuestion` + resume | `PendingQuestion`, `ctx.Ask<T>`, `Context.ResolveQuestion`, `Chat` pending answer |
| `Outbox[T]` + dispatcher | `PendingAction`, `IOutboxDispatcher`, `OutboxRetryPolicy` |
| `ScenarioLab` / traces / eval | `ScenarioLab`, `RunTrace`, `EvalRunner`, `OnlineEvaluator` |
| Python knowledge pipeline | `Reactifact.Knowledge` + `.Sqlite`/`.Postgres`/`.Cloud` |
| Python CLI `knowledge sync/jobs` | `reactifact knowledge sync|jobs` |
| Python FastAPI traces/chat | `Reactifact.AspNetCore` эндпоинты + опциональный `Reactifact.AspNetCore.Dashboard` (шаблоны/страницы) |

## Завершённый паритет (v0.53)

- **Ядро runtime:** типизированные артефакты/контекст/патчи/коммиты, optimistic
  concurrency, канонический JSON/хеши, provenance/`Why`/`Sources`, реактивные
  flow с портами/стадиями/debounce/AnyOf/Join/Scope, детерминированные
  параллельные генерации, бюджеты, fail-loud/изолированные ошибки, HITL, outbox
  с retry, ресурсы/DI, `Changes`, `Linked<T>`, `Updated<T>`, `[Node]`-биндер и
  source generator, `WebSource`, branch/merge с per-type резолверами.
- **AI:** собственный слой провайдеров (OpenAI-совместимые/Anthropic/Gemini/
  Ollama), стриминг, tool loop, типизированные события, tool policy/catalog/
  deferred groups, компакция наблюдений, structured output, `LLMSpec`/
  `EmbeddingSpec`/`DotEnv`, resilient-обёртки, `AddToolAgent` HITL, legacy-мост
  Microsoft.Extensions.AI, маскирование промптов.
- **AI production hardening (v0.47):** `Pricer`/`Pricing`/`UsageTracker`,
  `Quota`/`QuotaTracker`/`IQuotaStore`, лимиты токенов/стоимости и исходы в
  runtime и `ToolLoop`, `AccountedLLMProvider`, async `OnlineEvalMetric`,
  `LLMJudge`, параллельный `EvalRunner` и загрузка JSON/JSONL через
  `EvalDatasetJson`.
- **Паритет рецептов и примеров (v0.48):** flow-рецепты `PlanExecute`,
  `MapReduce`, `ReflectionLoop` и `Swarm`; пакет `Reactifact.Sandbox`
  (fake- и Docker/Podman-бэкенды, `SandboxTool`); примеры `Crew`, `Tour`,
  `MedicLab`, `Repair`, `CodeReview`, `ForkLab` и `Workspaces`.
- **Audit hardening (v0.48.1):** отчёты `Audit.BuildReport` с провенансом,
  хешами артефактов, локаторами источников и маркерами `CodeVersion`/`ModelId`/
  `PromptVersion`/`Metadata` (JSON/Markdown); усиленный Support-пример со
  стабильными business-id/refund key, привязкой approval к хешу решения и TTL,
  отклонением устаревших approval; SQLite trace store в режиме WAL.
- **Оставшиеся примеры (v0.49):** `FinTechAudit` (audit-отчёт + воспроизводимый
  хеш), `SandboxExample` (fake/Docker-исполнение кода), `StarterApp`
  (structured/RAG/tools/chat/traces) и `RepoAgent` (деструктивный commit за
  approval).
- **A2A и медиа-провайдеры (v0.50):** пакет `Reactifact.A2A` (JSON-RPC 0.3
  клиент, сервер Agent Card/JSON-RPC, хранилище задач, SSE-стриминг,
  `A2AAgentTool` и HITL-узел `AddRemoteAgent`) и медиа-провайдеры
  `IImageProvider`/`OpenAICompatibleImageProvider`,
  `ISpeechProvider`/`OpenAICompatibleSpeechProvider`,
  `ITranscriberProvider`/`OpenAICompatibleTranscriber` с env-фабриками.
- **Видео и малые примеры (v0.51):** `VideoProvider` (Sora, Runway, Luma,
  OpenRouter; submit/poll/download + env-фабрика) и примеры `FlowQuickstart`,
  `ApprovalGate`, `ChatExample`, `ToolLoopPolicy`.
- **Capture, аудит и калибровка (v0.52):** `SourceCapture`/`ExtractorIdentity`/
  `ResolvedSource`/`CaptureStore` (`InMemoryCaptureStore`, `FileCaptureStore`),
  `Capture.VerifyCaptureBytes`/`VerifyExtraction`/`VerifyAttestation`, флаги
  коллизий ключей/результатов, `CaptureFromMetadata`;
  `ISource.ResolveCapturedAsync`/`CaptureIdentity` с сырыми байтами/revision для
  файловых, CSV и web-источников; `AddMaterializeDoc(..., capture: true)` и
  проброс capture в knowledge-пайплайне (документ/архив/чанки/ссылки/ошибки);
  хеш-схема `AuditReport` (`HashAlgorithm`/`HashCanonicalization`/`HashScope`),
  `CodeVersionDirty`, capture-квитанции, replay-записи и именованные
  canonicalizer-ы; `FixtureCase`/`FixtureManifest`/`CalibrationReport`/
  `CalibrateExtractorAsync`; captures в FinTechAudit; усиленный Support-пример
  (`refund:{order_id}`, теги алгоритма/канонизации хеша решения,
  `ApprovalState` включая `Unverifiable`, `ApprovalHashCanonicalization`,
  строгая проверка числовых/валютных токенов).
- **Неоднозначные join и replay-провенанс (v0.53):** запрет duplicate
  artifact type в `Flow.Join`; fail-loud `AmbiguousJoinError` до коммита с
  кандидатами/node/event/run/generation/context hash и `ToDictionary()`;
  opt-in `JoinDuplicatePolicy.LatestBy(...)`/`FromSelector(...)`;
  `Replay.VerifyState`/`ReplayStateMismatch`/`ReplayDrift` и
  `Replay.RecordProvenance` с `AuditReport.Replays`; `Flow.Warnings()`
  (`join_multiple_producers`); повтор отложенной генерации в том же Context
  после неоднозначного join.
- **Веб/UI:** Python-паритетные `/traces`, `/sessions`, `/hitl`, `/contracts`,
  колонки трасс, теги/аннотации, сравнение/экспорт, trace redaction,
  канонический SSE-чат `/api/chat/stream`, `/api/runs/{sid}`, онлайн-eval
  эндпоинты.
- **Персистентность:** сериализатор контекста, replay, in-memory/file/SQLite/
  PostgreSQL сессии (append-log + компакция), SQLite/PostgreSQL трассы с
  durable-тегами, PostgreSQL чекпоинты.
- **Knowledge:** полный пайплайн (коннекторы/экстракторы/чанкеры/эмбеддеры/
  индексы/rerank/docstore/archive), retrieval eval, `IndexSource`, `IngestStep`,
  skills, SQLite/PostgreSQL, pgvector, Qdrant REST, Chroma HTTP v1, GitLab/
  Confluence/облачные коннекторы, PDF/DOCX/XLSX/PPTX, job ledger/runner/
  refresher/CLI/web API, переиспользуемый роутер `MapKnowledge`,
  `AddSearchSources`/`AddMaterializeDoc`, `CasesFromDataset`, durable-теги SQLite,
  инкрементальное состояние, MMR/max-per-doc/ACL.
- **Догоняющий паритет приложений (после v0.53):** `Reactifact.Mcp.AspNetCore.MapMcp`
  (JSON-RPC-over-HTTP эндпоинт); `Reactifact.ChatMcp` (чат + MCP в одном
  процессе, scope `chat`/`mcp`, два дашборда, классификация ошибок);
  интерактивные `MedicLab` chat/web с HITL deepen/stop; интерактивные `Repair`
  chat/web с выбором дизайна, approval HITL и CSV-сметой; `ForkLab` SSE web +
  Mermaid provenance; `KnowledgeFormats serve` (`/knowledge/` + `/api/query`);
  `KnowledgeScenarios` (GPU cost, greeting, memory); `Workspaces` — опциональный
  Basic-auth `/admin/traces` и Postgres trace store (`TRACES_DSN`).
- **DevOps/Support/Knowledge примеры:** портированные flow, HITL, guardrails/
  authz, память, tools, чат/веб, колонки трасс, online evaluation, branches
  demo. Также `Reactifact.Outbox` (кейсы идемпотентной доставки),
  `Reactifact.Masking` (маскирование свободного текста/типизированного
  отчёта), `Reactifact.CodeReview` (ревью diff), `Reactifact.ForkLab`
  (ветвление/merge в исследовании) и `Reactifact.Workspaces` (несколько
  приложений с раздельными trace-дашбордами).

- **Типизированные expectations, общий approval state, MCP-трассировка и несколько дашбордов (паритет 0.46):**
  `Expectation`/`ExpectationOp`/`ExpectationAction`/`ExpectationManifest`/
  `ExpectationResult`/`ExpectationViolation` с pre-commit проверками BLOCK/FLAG,
  засеванием манифеста и полями `AuditReport`; общий `ApprovalState` перенесён
  в core; standalone-трассы вызовов
  MCP-сервера (`McpTraceConfig`, `McpRequestInfo`, `McpToolCall`,
  `McpTraceColumns`); изоляция браузерных настроек по `dashboardId` для
  нескольких дашбордов трасс; pre-registered ожидания и audit-квитанция в
  Support-примере (endpoint + CLI); опциональные пакеты
  `Reactifact.Masking.Sqlite`, `Reactifact.A2A.AspNetCore` и
  `Reactifact.Knowledge.Cli`.

## Отличия дизайна

- **Явная типизация вместо интроспекции аннотаций.** В C# нет
  `Annotated[T, Unscoped()]`/`get_type_hints`; проводка явная через порты и
  сигнатуры методов. `Reactifact.Generators` даёт compile-time биндинг
  `[Node]`-методов с reflection-fallback.
- **Records и явные валидаторы вместо Pydantic.** Сериализация —
  `System.Text.Json`; канонический JSON отличается от Python, поэтому хеши
  детерминированы внутри .NET, но не побайтово совпадают между языками.
  Тег канонизации .NET по умолчанию — `reactifact-canonical-v1` (не Python
  `canonical-json-v1`), для старых квитанций есть реестр именованных
  canonicalizer-ов.
- **Защита join живёт на `Flow.Join`.** В .NET нет классов
  `CorrelatedConsume`/`JoinConsume`; запрет duplicate type,
  `JoinDuplicatePolicy` (`Error`/`LatestBy`/`FromSelector`),
  `AmbiguousJoinError` и проверка replay применяются к `Flow.Join` и runtime.
  Fail-loud ошибки узлов используют .NET-обёртку `NodeExecutionException` с
  `AmbiguousJoinError` внутри; при `IsolateErrors` они записываются как
  изолированные ошибки узла.
- **Type id по умолчанию — полные CLR-имена** (`Namespace.Type`) с
  `[ArtifactType("...")]` для стабильных контрактов. Для восстановления
  состояния нужна регистрация типов через `ArtifactTypes.Register<T>()`.
- **Single-writer порядок коммитов.** Узлы могут идти параллельно
  (`MaxConcurrency`), но коммиты применяются последовательно в стабильном
  порядке.
- **Отдельные knowledge-пакеты.** Ядро не зависит от AI/БД; опциональные пакеты
  добавляют провайдеры, хранилища, ASP.NET Core, MCP, masking, logging,
  knowledge и облачные коннекторы. В Python — extras одного пакета.
- **Qdrant parity включает retry и TLS:** `QdrantIndex` повторяет HTTP
  408/429/5xx и transport-ошибки с exponential backoff + jitter, учитывает
  `Retry-After`, поддерживает TLS-опции `verify`/`caCertificatePath`,
  реализует `IAsyncDisposable` и отдаёт `SourceException.StatusCode`;
  некорректные метаданные коллекции трактуются как неизвестная размерность.
- **Chroma работает по HTTP v1 API** (а не через встраивание Python `chromadb`);
  GCS/Azure используют REST с bearer/SAS/SharedKey; S3 — AWSSDK.S3.
- **PDF-экстрактор без зависимостей** для типичных content streams; сложные
  кодировки, OCR и зашифрованные PDF не поддерживаются (в Python опциональный
  `pypdf`).
- **Режим дочерних страниц Confluence — типизированный enum**
  (`ConfluenceChildrenMode.Never/Always/Auto`) вместо `bool | "auto"`.

## Известные пробелы

- В Python-репозитории E2B-адаптер тоже только в виде policy (SDK/адаптер не
  поставляется); `Reactifact.Sandbox` содержит fake- и Docker/Podman-бэкенды и
  `E2BSandboxPolicy`-заглушку. В .NET портирован весь набор примеров, включая
  малые quickstart/approval/chat/policy.
- Часть продвинутых Python-eval возможностей и E2B-адаптер песочницы (его нет
  и в Python-пакете) не реализованы; image/speech/transcription/video, A2A,
  учёт токенов/стоимости, квоты и метрики с LLM-судьёй доступны.
- `chat_mcp` использует `MapMcp` как stateless JSON-RPC POST-эндпоинт (без
  streamable-HTTP session manager/SSE на сервере); `McpServer` по-прежнему
  поддерживает stdio и пользовательские HTTP-транспорты.
- `MedicLab` использует детерминированные локальные фикстуры/гипотезы: live
  web (`MEDIC_LAB_URLS`), LLM-генерация гипотез/уточняющих вопросов/итогового
  отчёта и cross-claim связи противоречий пока не портированы. `Repair`
  остаётся детерминированным для каталога/плана/вариантов дизайна (пока нет
  LLM-дизайна/плана, image-preview и scenario-фикстур).
- Паритет CLI/tooling частичный: `new`, `daemon`, `doctor`, `check`, `config`,
  `eval`, `graph`, `replay`, `validate`, `branch`, `dev`, `demo` и
  `traces prune` есть только в Python; в .NET — `run`, `contracts`, `traces`,
  `scenario`, `skills`, `knowledge` и шаблоны `dotnet new` для agent/web (без
  daemon/fastapi_chat). Skills `from-crewai`/`from-langchain` объединены в
  `reactifact-migration`.
- Нет побайтово совместимого с Python канонического JSON; сохранённые контексты
  нельзя напрямую переносить между языками.
- HTTP-адаптеры делегируют auth/CORS/rate limiting/OpenAPI хосту; SSE
  однонаправленный без встроенного resume.
- Нормализованный PostgreSQL spans/HITL ledger и HA-планировщик knowledge-задач
  не встроены (есть однопроцессный `--cron`/refresher + дедупликация ledger).
