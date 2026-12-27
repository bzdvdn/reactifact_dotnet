# Reactifact for .NET — Documentation

Reactifact for .NET is an idiomatic C#/.NET 10 port of the Python framework
[Reactifact](https://github.com/bzdvdn/reactifact). This directory contains the
full English documentation. A complete Russian translation lives in
[`docs/ru/`](../ru/README.md).

## Start here

- [Getting started](getting-started.md) — build, first flow, examples,
  configuration and testing.
- [Core concepts](core-concepts.md) — `Context`, artifacts, patches, hashing,
  provenance, `Flow`, ports, runtime, budgets, HITL, branching and sources.
- [Examples](examples.md) — what each runnable example demonstrates and how to
  run it.
- [CLI reference](cli.md) — `run`, `contracts`, `traces`, `scenario`, `skills`
  and `reactifact-knowledge sync|jobs`.
- [Agent skills](skills.md) — `SKILL.md` pack for coding agents and the
  `reactifact skills list|show|install` commands.

## Guides

- [Agents and AI](agents-and-ai.md) — providers, `LLMSpec`, tool loop,
  `[Tool]`, `AddToolAgent`, structured output, pricing/quota/token accounting,
  LLM judge, resilience and the Microsoft.Extensions.AI bridge.
- [Knowledge and RAG](knowledge.md) — pipeline, connectors, extractors,
  chunkers, embedders, indexes, retrieval, job ledger, bridge sources, skills
  and evaluation.
- [Persistence](persistence.md) — context serialization, sessions, checkpoints,
  SQLite and PostgreSQL stores, replay and trace tags.
- [Observability and evaluation](observability.md) — traces, spans, trace UI,
  trace columns, redaction, structured logging, `ScenarioLab`, parallel eval,
  JSON/JSONL datasets, online evaluation and LLM judge.
- [Web and ASP.NET Core](web-and-aspnet.md) — `MapReactifact`, chat engine,
  SSE, canonical API endpoints, dashboard routes and host integration.
- [Security and reliability](security-and-reliability.md) — guardrails,
  authorization, prompt masking, outbox/idempotency, budgets, cancellation and
  error isolation.
- [Python parity](python-parity.md) — conceptual mapping, design differences,
  completed milestones and known gaps.
- [Parity matrix](parity-matrix.md) — pinned upstream baseline, application/framework/tooling status and quality gates.
- [Contributing](contributing.md) — repository conventions, code quality gates
  and how to update the public API snapshot.

## At a glance

| Area | Entry points |
| --- | --- |
| Core | `Reactifact` — `Context`, `Artifact<T>`, `Patch`, `Flow`, `Runtime`, `Application`, `Changes`, `Linked<T>`, `Updated<T>`, `Scope`, `SourceSearch`, `Budget`, `QuotaTracker`, `EvalRunner`, `Audit`, `Capture`, `Calibration`, `Replay`, `PlanExecute`, `MapReduce`, `ReflectionLoop`, `Swarm` |
| AI | `Reactifact.AI` — `ILLMProvider`, `ToolLoop`, `AddToolAgent`, `AccountedLLMProvider`, `LLMJudge`, `[Tool]`, `LLMSpec`, `FakeLLMProvider` |
| Sandbox | `Reactifact.Sandbox` — `ISandboxBackend`, `SandboxPolicy`, `FakeSandboxBackend`, `DockerSandboxBackend`, `SandboxTool` |
| Web | `Reactifact.AspNetCore` — `MapReactifact`, `MapReactifactChat`, `MapOnlineEval`; `Reactifact.AspNetCore.Dashboard` — `MapReactifactDashboard`, `MapReactifactTracePages`, `MapReactifactContractsPage`, trace UI templates; `Reactifact.Mcp.AspNetCore` — `MapMcp` |
| Persistence | `Reactifact.Sqlite`, `Reactifact.Postgres`, `Reactifact.Knowledge.Postgres` |
| Knowledge | `Reactifact.Knowledge`, `Reactifact.Knowledge.Sqlite`, `Reactifact.Knowledge.Cloud`, `Reactifact.Knowledge.AspNetCore` |
| A2A / media | `Reactifact.A2A` (client/remote agent), `Reactifact.A2A.AspNetCore` (server router), `Reactifact.AI` (`IImageProvider`, `ISpeechProvider`, `ITranscriberProvider`, environment factories) |
| Ops | `Reactifact.Logging`, `Reactifact.Cli`, `Reactifact.Knowledge.Cli`, `Reactifact.Mcp`, `Reactifact.Mcp.AspNetCore`, `Reactifact.Masking`, `Reactifact.Masking.Sqlite` |
