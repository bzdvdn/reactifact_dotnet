# Python parity matrix

Baseline: `bzdvdn/reactifact` **v0.46.0** at commit
`1a573ab6c16240b4f67c61043b7bde956f2e91d9` (pinned 2026-12-27).
Decisions and constraints: [ADR 0009](../adr/0009-stability-contract-and-mcp-http.md).

Status legend: **ported** (behavior covered and tested), **partial** (usable
subset; differences documented), **out of scope** (intentionally not part of the
1.0 parity freeze).

## Applications

| Upstream example | .NET example | Status | Notes |
| --- | --- | --- | --- |
| `chat` | `Reactifact.ChatExample` | ported | bounded `ChatMemory`, offline echo. |
| `chat_mcp` | `Reactifact.ChatMcp` | ported | shared trace store, `chat`/`mcp` scopes, two dashboards; MCP HTTP is stateless JSON-RPC POST via `MapMcp`. |
| `code_review` | `Reactifact.CodeReview` | ported | deterministic rules + optional LLM review. |
| `crew` | `Reactifact.Crew` | ported | deterministic decision + optional LLM reply. |
| `devops` | `Reactifact.DevOps` | ported | routing, tool agents, HITL, authz/guardrails, memory, online eval, branches, web. |
| `fintech_audit` | `Reactifact.FinTechAudit` | ported | audit receipt, captures, reproducible hash. |
| `forklab` | `Reactifact.ForkLab` | ported | branch/merge/conflict, SSE web, Mermaid provenance. |
| `knowledge` | `Reactifact.Knowledge` | ported | pipeline, claims/calculations, skills, eval, web, ScenarioLab scenarios. |
| `knowledge_base` | `Reactifact.KnowledgeBase` | ported | CLI ingest/query. |
| `knowledge_formats` | `Reactifact.KnowledgeFormats` | ported | 8 formats, job ledger, `serve` + `/knowledge/` + `/api/query`. |
| `masking` | `Reactifact.Masking` (example) | ported | offline/live/free-text/typed report invariants. |
| `medic_lab` | `Reactifact.MedicLab` | partial | deterministic hypotheses, scoring, chat/web HITL deepen/stop; no LLM hypotheses/deepening synthesis, `MEDIC_LAB_URLS` live web, cross-claim contradiction links. |
| `outbox` | `Reactifact.Outbox` | ported | exactly-once retry/replay scenarios. |
| `repair` | `Reactifact.Repair` | partial | deterministic facts/geometry/catalog/estimate/replan, chat/web HITL design/approval, CSV; no LLM design/plan, image preview, recorded scenario fixtures. |
| `repo_agent` | `Reactifact.RepoAgent` | ported | approval-gated destructive commit. |
| `sandbox` | `Reactifact.SandboxExample` | ported | fake + Docker/Podman backend; E2B policy-only upstream. |
| `starter_app` | `Reactifact.StarterApp` | ported | structured/RAG/tools/chat/traces/health web app. |
| `support` | `Reactifact.Support` | ported | deterministic decisions, approval hardening, receipts, expectations, web. |
| `tour` | `Reactifact.Tour` | ported | 19 deterministic scenes. |
| `workspaces` | `Reactifact.Workspaces` | ported | shared trace store, scoped dashboards/chats, optional Basic-auth admin + Postgres trace store. |
| `approval_gate`, `flow_quickstart`, `tool_loop_policy` | corresponding examples | ported | standalone small examples. |
| `demo` | `Reactifact.Demo` | ported | cited finance answer + stable hash. |

## Framework surface

| Area | Status | Notes |
| --- | --- | --- |
| Core runtime, Flow, HITL, outbox, replay, audit/capture | ported | public API snapshots; package boundary tests. |
| AI providers (OpenAI-compatible/Anthropic/Gemini/Ollama), ToolLoop, policies, media | ported | unit/contract tests; live provider smoke is environment-gated. |
| MCP client + server | ported | lifecycle/resources/prompts client; server tracing; `MapMcp` stateless HTTP; no streamable-HTTP session/SSE server. |
| ASP.NET Core API, chat, dashboard, knowledge pages | ported | auth conventions, CSP, body limits, SSE. |
| Persistence: memory/file/SQLite/PostgreSQL | ported | migrations/compaction/async stores; PostgreSQL requires `REACTIFACT_TEST_POSTGRES` for full local coverage. |
| Knowledge pipeline, connectors, extractors, indexes | ported | PDF parser limited (no OCR/encrypted/complex encodings); Chroma HTTP v1; cloud via REST/S3. |
| A2A client/server, media/video providers | ported | see Python parity design notes. |
| CLI commands | partial | .NET: `run`, `contracts`, `traces`, `scenario`, `skills`, `knowledge`; Python also has `new`, `daemon`, `doctor`, `check`, `config`, `eval`, `graph`, `replay`, `validate`, `branch`, `dev`, `demo`, `traces prune`. |
| Templates | partial | `reactifact-agent`, `reactifact-web`; no daemon/fastapi_chat templates. |
| Agent skills | partial | .NET pack uses `reactifact-migration`; upstream has separate `from-crewai`/`from-langchain` skills. |
| Canonical JSON / context hashes | out of scope | deterministic within .NET; not byte-identical with Python; persisted contexts not interchangeable. |

## Quality gates

- Public API approval snapshots for all published runtime packages.
- Package boundary tests for every package family.
- Coverage floors plus non-regression ratchet (`scripts/check_coverage.py --ratchet
  scripts/coverage-baseline.json`).
- CI: Release build, tests with pgvector PostgreSQL, coverage, stress,
  benchmark smoke, vulnerable dependencies, formatting, template smoke and
  package/CLI install smoke; native AOT smoke in a separate job.
