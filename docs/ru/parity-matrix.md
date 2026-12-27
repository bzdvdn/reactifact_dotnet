# Матрица соответствия Python

Базовая версия: `bzdvdn/reactifact` **v0.46.0**, commit
`1a573ab6c16240b4f67c61043b7bde956f2e91d9` (зафиксировано 2026-12-27).
Решения и ограничения: [ADR 0009](../adr/0009-stability-contract-and-mcp-http.md).

Статусы: **ported** (поведение покрыто тестами), **partial** (рабочий срез,
отличия задокументированы), **out of scope** (осознанно вне паритета 1.0).

## Приложения

| Python пример | .NET пример | Статус | Примечания |
| --- | --- | --- | --- |
| `chat` | `Reactifact.ChatExample` | ported | ограниченный `ChatMemory`, офлайн echo. |
| `chat_mcp` | `Reactifact.ChatMcp` | ported | общий trace store, scope `chat`/`mcp`, два дашборда; MCP HTTP — stateless JSON-RPC POST через `MapMcp`. |
| `code_review` | `Reactifact.CodeReview` | ported | детерминированные правила + опциональный LLM. |
| `crew` | `Reactifact.Crew` | ported | детерминированное решение + опциональный LLM-ответ. |
| `devops` | `Reactifact.DevOps` | ported | routing, tool-агенты, HITL, authz/guardrails, память, online eval, branches, web. |
| `fintech_audit` | `Reactifact.FinTechAudit` | ported | audit-отчёт, captures, воспроизводимый hash. |
| `forklab` | `Reactifact.ForkLab` | ported | branch/merge/conflict, SSE web, Mermaid provenance. |
| `knowledge` | `Reactifact.Knowledge` | ported | pipeline, claims/calculations, skills, eval, web, ScenarioLab. |
| `knowledge_base` | `Reactifact.KnowledgeBase` | ported | CLI ingest/query. |
| `knowledge_formats` | `Reactifact.KnowledgeFormats` | ported | 8 форматов, job ledger, `serve` + `/knowledge/` + `/api/query`. |
| `masking` | `Reactifact.Masking` (пример) | ported | offline/live, free-text/typed report. |
| `medic_lab` | `Reactifact.MedicLab` | partial | детерминированные гипотезы, scoring, chat/web HITL deepen/stop; нет LLM-гипотез/синтеза, `MEDIC_LAB_URLS` live web, cross-claim связей противоречий. |
| `outbox` | `Reactifact.Outbox` | ported | exactly-once retry/replay сценарии. |
| `repair` | `Reactifact.Repair` | partial | детерминированные факты/геометрия/каталог/смета/replan, chat/web HITL дизайн/approval, CSV; нет LLM-дизайна/плана, image preview, scenario-фикстур. |
| `repo_agent` | `Reactifact.RepoAgent` | ported | commit за approval. |
| `sandbox` | `Reactifact.SandboxExample` | ported | fake + Docker/Podman; E2B только policy. |
| `starter_app` | `Reactifact.StarterApp` | ported | structured/RAG/tools/chat/traces/health. |
| `support` | `Reactifact.Support` | ported | детерминированные решения, approval hardening, receipts, expectations, web. |
| `tour` | `Reactifact.Tour` | ported | 19 детерминированных сцен. |
| `workspaces` | `Reactifact.Workspaces` | ported | общий trace store, scoped дашборды/чаты, опциональный Basic-auth admin + Postgres trace store. |
| `approval_gate`, `flow_quickstart`, `tool_loop_policy` | соответствующие примеры | ported | малые отдельные примеры. |
| `demo` | `Reactifact.Demo` | ported | цитируемый финансовый ответ + стабильный hash. |

## Поверхность фреймворка

| Область | Статус | Примечания |
| --- | --- | --- |
| Core runtime, Flow, HITL, outbox, replay, audit/capture | ported | публичные API-снимки; package boundary тесты. |
| AI-провайдеры (OpenAI-compatible/Anthropic/Gemini/Ollama), ToolLoop, политики, медиа | ported | unit/contract тесты; live smoke зависит от окружения. |
| MCP client + server | ported | lifecycle/resources/prompts, tracing сервера, `MapMcp` stateless HTTP; нет streamable-HTTP session/SSE сервера. |
| ASP.NET Core API, chat, dashboard, knowledge pages | ported | auth-конвенции, CSP, лимиты, SSE. |
| Персистентность: memory/file/SQLite/PostgreSQL | ported | миграции/компакция/async; для полного локального покрытия PostgreSQL нужен `REACTIFACT_TEST_POSTGRES`. |
| Knowledge pipeline, connectors, extractors, indexes | ported | PDF-парсер ограничен (без OCR/шифрования/сложных кодировок); Chroma HTTP v1; cloud через REST/S3. |
| A2A client/server, media/video providers | ported | см. design notes в Python parity. |
| CLI-команды | partial | .NET: `run`, `contracts`, `traces`, `scenario`, `skills`, `knowledge`; в Python также `new`, `daemon`, `doctor`, `check`, `config`, `eval`, `graph`, `replay`, `validate`, `branch`, `dev`, `demo`, `traces prune`. |
| Шаблоны | partial | `reactifact-agent`, `reactifact-web`; нет daemon/fastapi_chat шаблонов. |
| Agent skills | partial | в .NET `reactifact-migration` вместо отдельных `from-crewai`/`from-langchain`. |
| Canonical JSON / context hashes | out of scope | детерминированы в .NET, не побайтово совпадают с Python; сохранённые контексты не взаимозаменяемы. |

## Quality gates

- Публичные API-снимки для всех опубликованных runtime-пакетов.
- Package boundary тесты для всех семейств пакетов.
- Coverage-пороги + ratchet без регрессий (`scripts/check_coverage.py --ratchet
  scripts/coverage-baseline.json`).
- CI: Release build, тесты с pgvector PostgreSQL, coverage, stress, benchmark
  smoke, уязвимые зависимости, форматирование, template smoke и package/CLI
  install smoke; native AOT smoke отдельным job.
