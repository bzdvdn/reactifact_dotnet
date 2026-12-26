# Примеры

Все примеры — обычные консольные проекты `net10.0` в каталоге `examples/` с
общим [`examples/Directory.Build.props`](../../examples/Directory.Build.props).
У каждого есть README, `appsettings.json`, опционально `.env.example` и
профили запуска для web/chat режимов.

## Reactifact.Demo

Порт Python `reactifact demo`: считает отклонение cloud spend за Q2 из CSV
бюджета/транзакций и policy-документа, цитирует источники, строит provenance и
печатает одинаковый hash контекста при повторном запуске.

```bash
dotnet run --project examples/Reactifact.Demo
```

## Reactifact.Support

Refund-ассистент Northstar: `Question → lookup-order (@tool fetch_order) +
retrieve-policy → Join → decide → reply/approval HITL → finalize`. Опциональная
LLM только перефразирует проверенные факты (выдуманные числовые/валютные
токены приводят к fallback); решения имеют pre-registered `BLOCK`-ожидания и
audit-квитанцию (`GET /api/support/receipt/{sessionId}`/CLI), approval привязан
к точному хешу решения с тегами алгоритма/канонизации и TTL, использует
business-key `refund:{order_id}` и возобновляется через чат с `Reply.ApprovalState`
(approved/rejected/stale/expired/unverifiable) и
`Reply.ApprovalHashCanonicalization` с тегом проверки.

```bash
dotnet run --project examples/Reactifact.Support              # CLI-сценарии
dotnet run --project examples/Reactifact.Support -- --llm     # LLM-текст
dotnet run --project examples/Reactifact.Support -- web       # :5080
```

Маршруты: `/`, `POST /chat`, `/api/chat`, `/api/chat/stream`,
`/api/runs/{sid}`, `/traces`, `/sessions`, `/hitl`, `/contracts`, `/health`.

## Reactifact.ChatMcp

Один процесс с типизированным чатом и MCP-сервером: общий детерминированный
каталог и общий trace store, раздельные scope `chat`/`mcp`, два дашборда
(`/dashboards/chat/traces`, `/dashboards/mcp/traces`). `MapMcp` публикует
JSON-RPC по HTTP на `/mcp`; `McpTraceConfig` пишет standalone-трассы вызовов
инструментов и классифицирует JSON `{"error": ...}` как trace-ошибку.

```bash
dotnet run --project examples/Reactifact.ChatMcp
dotnet run --project examples/Reactifact.ChatMcp -- web            # :5084
```

## Reactifact.DevOps

Мульти-агентный DevOps-ассистент: router → специалисты Kubernetes/GitLab/Ansible
(tool-агенты с HITL clarify/approve или детерминированный fallback), ресурсы и
политики по пользователям, guardrails, память, колонки трасс, SSE-чат, online
eval и демо ветвления/merge.

```bash
dotnet run --project examples/Reactifact.DevOps
dotnet run --project examples/Reactifact.DevOps -- chat
dotnet run --project examples/Reactifact.DevOps -- web          # :5081
dotnet run --project examples/Reactifact.DevOps -- safety
dotnet run --project examples/Reactifact.DevOps -- catalog
dotnet run --project examples/Reactifact.DevOps -- branches
dotnet run --project examples/Reactifact.DevOps -- online-eval
```

Веб-маршруты включают чат/SSE, `/traces`, `/sessions`, `/hitl`, `/contracts`,
`POST /api/evals/run`, `GET /api/evals/report|summary`. Заголовок `X-User`
выбирает `admin1` (все агенты) или `admin2` (запрет `ansible`). `branches`
показывает реактивный fan-in, чистый merge веток, branch/parent metadata трасс и
per-type резолверы конфликтов.

## Reactifact.Knowledge

Полный knowledge-ассистент: `[Node]`-flow planner/search/resolver/evidence/
claims/calculation/answer с `Changes`, `Linked`/`Updated`, owner-aware `Scope`,
SQLite-хранилищами, skills, retrieval eval, SSE-чатом и UI `/knowledge/` со
статусом и задачами.

```bash
dotnet run --project examples/Reactifact.Knowledge                 # демо (3580)
dotnet run --project examples/Reactifact.Knowledge -- chat
dotnet run --project examples/Reactifact.Knowledge -- eval
dotnet run --project examples/Reactifact.Knowledge -- web          # :5082
```

Опции: `--docs=<dir>`, `--data=<dir>`, `--url=<url>`. Эндпоинты:
`/api/chat/stream`, `/api/runs/{sid}`, `/traces`, `/contracts`, `/knowledge/`,
`/api/knowledge/status`, `/api/knowledge/jobs*` (и алиасы
`/knowledge/api/knowledge`). Колонки трасс показывают `Question`, `Answer` и
`Sources` полным JSON.

## Reactifact.KnowledgeFormats

Генерирует корпус из восьми форматов (Markdown, CSV, JSON, XML, XLSX, DOCX,
PPTX, PDF) и прогоняет его через `AutoExtractor`, `SectionsChunker`,
`SqliteIndex`, `SqliteDocumentArchive`, `SqliteJobLedger` и
`KnowledgeJobRunner`, затем выполняет гибридный запрос и печатает историю задач.

```bash
dotnet run --project examples/Reactifact.KnowledgeFormats
dotnet run --project examples/Reactifact.KnowledgeFormats -- --json
dotnet run --project examples/Reactifact.KnowledgeFormats -- --data /tmp/formats --reset
dotnet run --project examples/Reactifact.KnowledgeFormats -- serve   # :5085, /knowledge/ + /api/query
```

## Reactifact.KnowledgeBase

Минимальный KB CLI (порт `examples/knowledge_base/build.py`): индексирует
каталог docs детерминированным эмбеддером и отвечает на запрос.

```bash
dotnet run --project examples/Reactifact.KnowledgeBase -- \
  --docs examples/Reactifact.Knowledge/docs \
  --db .kb/knowledge.db --state .kb/state.json --store json \
  --cache .kb/embeddings.json --query "authentication" --top-k 3
```

## Reactifact.Outbox

Детерминированный outbox-демо из семи кейсов: commit → dispatch,
ре-деривация, два продюсера, слияние веток, replay/сериализация, ошибка →
`RetryAction` и app-owned retry-обёртка. Узел внедряет `Outbox` и пишет
`PendingAction`; никакого I/O внутри узла нет.

```bash
dotnet run --project examples/Reactifact.Outbox
```

## Reactifact.Masking

Маскирует таблицу сотрудников (имена через `DictionaryDetector`, email/телефоны
через `RegexDetector`) с `MaskingLLM` + `PlaceholderCodec`, показывает, что именно
получает провайдер, и печатает восстановленный свободный текст или типизированный
`EmployeeReport` из `StructuredLLM`. Пример проверяет, что ни одно исходное
значение не ушло в запрос, и возвращает ненулевой код при ошибке проверки.

```bash
dotnet run --project examples/Reactifact.Masking # свободный текст
dotnet run --project examples/Reactifact.Masking -- --json
dotnet run --project examples/Reactifact.Masking -- --live # настроенный провайдер
```

## Reactifact.CodeReview

Агент ревью unified diff: `parse_diff` создаёт по `ChangedFile` на путь,
`review_file` объединяет детерминированные правила (`eval`/`exec`,
`shell=True`, захардкоженные секреты, голый `except`, `TODO`/`FIXME`, debug
`print`) с опциональными находками LLM, а `build_report` связывает
Markdown-отчёт `ReviewReport` со всеми проверенными файлами.

```bash
dotnet run --project examples/Reactifact.CodeReview -- --demo
dotnet run --project examples/Reactifact.CodeReview -- --demo --json
git diff | dotnet run --project examples/Reactifact.CodeReview
dotnet run --project examples/Reactifact.CodeReview -- --diff changes.diff --instructions "focus on security"
dotnet run --project examples/Reactifact.CodeReview -- --demo --llm
```

## Reactifact.ForkLab

Исследование с ветвлением: один вопрос выполняется стратегиями depth (1
сильная находка) и breadth (3 находки) на отдельных ветках `Context.Branch`,
затем трёхсторонний merge (с опциональной явной политикой конфликтов) и
оценка объединённых доказательств в синтезированный `Answer` со связями
`supported_by` ко всем находкам.

```bash
dotnet run --project examples/Reactifact.ForkLab
dotnet run --project examples/Reactifact.ForkLab -- --conflict
dotnet run --project examples/Reactifact.ForkLab -- --question "Why?" --json
dotnet run --project examples/Reactifact.ForkLab -- --llm
dotnet run --project examples/Reactifact.ForkLab -- --mermaid
dotnet run --project examples/Reactifact.ForkLab -- web            # :5086 SSE + Mermaid provenance
```

## Reactifact.Workspaces

Два независимых приложения (`research` и `ops`) в одном процессе ASP.NET Core
с общим trace-хранилищем и раздельными дашбордами/чатами через
`ScopedTraceStore` и префиксы `MapReactifact`/`MapReactifactChat`.

```bash
dotnet run --project examples/Reactifact.Workspaces
dotnet run --project examples/Reactifact.Workspaces -- web          # :5083
dotnet run --project examples/Reactifact.Workspaces -- web --url=http://127.0.0.1:5090 --data=.workspaces
```

Маршруты: `/` (лендинг), `/research/`, `/ops/`, `/research/traces`,
`/ops/traces`, `/research/contracts`, `/ops/contracts`, `/research/api/chat`,
`/ops/api/chat` и `/health`. `TRACE_USER`/`TRACE_PASSWORD` включают Basic-auth
`/admin/traces`; `TRACES_DSN` (или `REACTIFACT_TRACES_POSTGRES`) переключает
trace store на PostgreSQL.

## Reactifact.Crew

CrewAI-подобная последовательная support-команда на типизированном flow:
`check_policy` → `decide` → `draft_reply`. Решение детерминированное; LLM
только перефразирует ответ при наличии, с честным fallback.

```bash
dotnet run --project examples/Reactifact.Crew
dotnet run --project examples/Reactifact.Crew -- --ticket "refund order 7" --llm
```

## Reactifact.Tour

Девятнадцать компактных офлайн-сцен: состояние/версии, реактивный fan-out,
durable SQLite-сессия и replay, опциональная модель, resilience, типизированный
HITL, keyed resources, метрики retrieval, time travel/fork, progress-события,
конфликты/merge, subflow, map-reduce, swarm, replay, эксперимент, валидация,
память и каталог инструментов.

```bash
dotnet run --project examples/Reactifact.Tour
dotnet run --project examples/Reactifact.Tour -- --scene map_reduce --json
dotnet run --project examples/Reactifact.Tour -- --json
```

## Reactifact.MedicLab

Лаборатория гипотез: вопрос порождает четыре гипотезы, каждая исследуется по
фикстурам `pages/*.md` с детерминированной оценкой поддержки/противоречий/
покрытия/уверенности и ранжируется в отчёт с явной неопределённостью.
`chat` и `web` используют интерактивный flow: после оценки гипотез можно
углубить одну по номеру (`0`–`3`/`H3`) или ответить `stop` для отчёта.

```bash
dotnet run --project examples/Reactifact.MedicLab
dotnet run --project examples/Reactifact.MedicLab -- --json
dotnet run --project examples/Reactifact.MedicLab -- chat
dotnet run --project examples/Reactifact.MedicLab -- web            # :5087
```

## Reactifact.Repair

Бюджетно-осознанный планировщик ремонта: разбирает факты, считает геометрию,
выбирает дизайн и план, ценит материалы из `data/price.csv`, предупреждает о
превышении бюджета и перепланирует с этапа плана вместо подгонки итога.

```bash
dotnet run --project examples/Reactifact.Repair
dotnet run --project examples/Reactifact.Repair -- --budget 5000
dotnet run --project examples/Reactifact.Repair -- --csv estimate.csv
dotnet run --project examples/Reactifact.Repair -- chat
dotnet run --project examples/Reactifact.Repair -- web            # :5088
```

`chat` и `web` добавляют HITL выбора дизайна и финального approval; web-хост
также отдаёт `/api/runs/{sessionId}/estimate.csv`.

## Reactifact.FinTechAudit

Детерминированный финансовый аудит по `transactions.csv`, `budget.csv` и
`policy.md`: вычисленные spend/variance, связи провенанса, raw-source
`SourceCapture`-квитанции для каждого материализованного документа, отчёт
`Audit.BuildReport` с хеш-схемой, версиями кода/модели/промпта и таблицей
captures, и проверка совпадения хеша повторного запуска.

```bash
dotnet run --project examples/Reactifact.FinTechAudit
dotnet run --project examples/Reactifact.FinTechAudit -- --brief
dotnet run --project examples/Reactifact.FinTechAudit -- --json
```

## Reactifact.SandboxExample

Пишет Python-скрипт в свежую песочницу, запускает его и возвращает
типизированный `CodeResult`; fake-бэкенд работает офлайн, `--backend docker`
использует реальную изоляцию Docker/Podman и fail-closed при недоступности.

```bash
dotnet run --project examples/Reactifact.SandboxExample
dotnet run --project examples/Reactifact.SandboxExample -- --json
dotnet run --project examples/Reactifact.SandboxExample -- --backend docker --image python:3.12-slim
```

## Reactifact.StarterApp

Один процесс ASP.NET Core: `POST /api/ask` (`agent` — structured-вызов, `rag` —
офлайн-retrieval с цитатами, `tools` — HITL tool-агент), `POST /api/chat` с
сессиями, `/api/provider`, `/api/ready`, `/traces` и минимальный UI на `/`.

```bash
dotnet run --project examples/Reactifact.StarterApp
curl -s localhost:5000/api/ask -H 'content-type: application/json' -d '{"mode":"rag","question":"how do refunds work?"}'
```

## Reactifact.RepoAgent

Кодовый агент по маленькому репозиторию: `read_file` и `run_tests` выполняются
свободно, но деструктивный `git_commit` ставится на паузу как
`PendingQuestion(kind=approval)` и запускается только после
`ToolApprovalAnswer`; `--deny` показывает путь без выполнения.

```bash
dotnet run --project examples/Reactifact.RepoAgent
dotnet run --project examples/Reactifact.RepoAgent -- --json
dotnet run --project examples/Reactifact.RepoAgent -- --deny
```

## Reactifact.FlowQuickstart

Короткий node-first Flow: типизированные вызовы `Ticket → check_policy →
decide → draft_reply`, связанный provenance и один запуск приложения.

```bash
dotnet run --project examples/Reactifact.FlowQuickstart
```

## Reactifact.ApprovalGate

Approval gate в одной chat-сессии: свободный ответ интерпретируется
`ApprovalInterpreter`, неясный ответ продолжает ожидание, а деплой происходит
только при явном approval.

```bash
dotnet run --project examples/Reactifact.ApprovalGate
```

## Reactifact.ChatExample

Минимальный офлайн echo-чат: одна модель `ConversationMessage` для обеих
сторон, персистентность сессии и ограничение `ChatMemory { Keep = 4 }`.

```bash
dotnet run --project examples/Reactifact.ChatExample
```

## Reactifact.ToolLoopPolicy

Защищённый streamed tool loop: детерминированные вызовы, `GuardTool` блокирует
деструктивное удаление, сворачивание наблюдений, прогресс `OnToolResult` и
типизированные события `OnEvent`.

```bash
dotnet run --project examples/Reactifact.ToolLoopPolicy
```

## Профили запуска

Web/chat-примеры содержат `Properties/launchSettings.json` с профилями (`Demo`,
`Web`, `Chat`, `Eval`, `Branches`, `OnlineEval`; новые примеры содержат `Demo`
плюс профили `Json`/`Replan`/`Conflict`/`Llm`/`Web`). Используйте их в IDE или:

```bash
dotnet run --project examples/Reactifact.DevOps --launch-profile Web
dotnet run --project examples/Reactifact.Knowledge --launch-profile Web
```
