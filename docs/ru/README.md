# Reactifact для .NET — Документация

Reactifact для .NET — идиоматичный порт Python-фреймворка
[Reactifact](https://github.com/bzdvdn/reactifact) на C# / .NET 10. В этом
каталоге — полная русскоязычная документация. Английская версия находится в
[`docs/en/`](../en/README.md).

## С чего начать

- [Быстрый старт](getting-started.md) — сборка, первый flow, примеры,
  конфигурация и тесты.
- [Базовые концепции](core-concepts.md) — `Context`, артефакты, патчи, хеши,
  provenance, `Flow`, порты, runtime, бюджеты, HITL, ветвление и источники.
- [Примеры](examples.md) — что показывает каждый запускаемый пример и как его
  запустить.
- [CLI](cli.md) — `run`, `contracts`, `traces`, `scenario`, `skills` и
  `reactifact-knowledge sync|jobs`.
- [Agent skills](skills.md) — встроенный набор `SKILL.md` для кодирующих агентов.

## Руководства

- [Агенты и AI](agents-and-ai.md) — провайдеры, `LLMSpec`, tool loop,
  `[Tool]`, `AddToolAgent`, structured output, цены/квоты/учёт токенов,
  LLM-судья, resilience и мост к Microsoft.Extensions.AI.
- [Knowledge и RAG](knowledge.md) — пайплайн, коннекторы, экстракторы,
  чанкеры, эмбеддеры, индексы, retrieval, журнал задач, bridge-источники,
  skills и оценка качества.
- [Персистентность](persistence.md) — сериализация контекста, сессии,
  чекпоинты, SQLite и PostgreSQL, replay и теги трасс.
- [Наблюдаемость и оценка](observability.md) — трассы, спаны, trace UI, колонки
  трасс, редактирование, структурированные логи, `ScenarioLab`, параллельный
  eval, JSON/JSONL-датасеты, online evaluation и LLM-судья.
- [Веб и ASP.NET Core](web-and-aspnet.md) — `MapReactifact`, chat engine, SSE,
  канонические API-эндпоинты, маршруты дашборда и интеграция с хостом.
- [Безопасность и надёжность](security-and-reliability.md) — guardrails,
  авторизация, маскирование промптов, outbox/идемпотентность, бюджеты, отмена
  и изоляция ошибок.
- [Соответствие Python](python-parity.md) — таблица соответствий, отличия
  дизайна, завершённые этапы и известные пробелы.
- [Матрица соответствия](parity-matrix.md) — зафиксированная база upstream, статусы приложений/фреймворка/tooling и quality gates.
- [Участие в разработке](contributing.md) — соглашения репозитория, проверки
  качества и обновление снимка публичного API.

## Кратко

| Область | Точки входа |
| --- | --- |
| Ядро | `Reactifact` — `Context`, `Artifact<T>`, `Patch`, `Flow`, `Runtime`, `Application`, `Changes`, `Linked<T>`, `Updated<T>`, `Scope`, `SourceSearch`, `Budget`, `QuotaTracker`, `EvalRunner`, `Audit`, `Capture`, `Calibration`, `Replay`, `PlanExecute`, `MapReduce`, `ReflectionLoop`, `Swarm` |
| AI | `Reactifact.AI` — `ILLMProvider`, `ToolLoop`, `AddToolAgent`, `AccountedLLMProvider`, `LLMJudge`, `[Tool]`, `LLMSpec`, `FakeLLMProvider` |
| Песочница | `Reactifact.Sandbox` — `ISandboxBackend`, `SandboxPolicy`, `FakeSandboxBackend`, `DockerSandboxBackend`, `SandboxTool` |
| Веб | `Reactifact.AspNetCore` — `MapReactifact`, `MapReactifactChat`, `MapOnlineEval`; `Reactifact.AspNetCore.Dashboard` — `MapReactifactDashboard`, `MapReactifactTracePages`, `MapReactifactContractsPage`, шаблоны trace UI; `Reactifact.Mcp.AspNetCore` — `MapMcp` |
| Хранилища | `Reactifact.Sqlite`, `Reactifact.Postgres`, `Reactifact.Knowledge.Postgres` |
| Knowledge | `Reactifact.Knowledge`, `Reactifact.Knowledge.Sqlite`, `Reactifact.Knowledge.Cloud`, `Reactifact.Knowledge.AspNetCore` |
| A2A / медиа | `Reactifact.A2A` (клиент/remote-агент), `Reactifact.A2A.AspNetCore` (серверный роутер), `Reactifact.AI` (`IImageProvider`, `ISpeechProvider`, `ITranscriberProvider`, env-фабрики) |
| Инфраструктура | `Reactifact.Logging`, `Reactifact.Cli`, `Reactifact.Knowledge.Cli`, `Reactifact.Mcp`, `Reactifact.Mcp.AspNetCore`, `Reactifact.Masking`, `Reactifact.Masking.Sqlite` |
