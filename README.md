# Reactifact for .NET

[![.NET 10](https://img.shields.io/badge/.NET-10.0-512BD4?logo=dotnet)](https://dotnet.microsoft.com/)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE)
[![Version](https://img.shields.io/badge/version-v0.1.0--rc.1-4f46e5)](https://github.com/bzdvdn/reactifact_dotnet/releases)
[![Tests](https://img.shields.io/badge/tests-630%20passing-15803d)](tests/Reactifact.Tests)

**Typed, reactive agent graphs for .NET 10** — an idiomatic C#/.NET port of the
Python framework [Reactifact](https://github.com/bzdvdn/reactifact) (`bzdvdn/reactifact`).

Reactifact models an agent application as a **versioned, typed `Context`** and a
**`Flow` of typed ports**. Nodes react to artifact lifecycle events, run in
deterministic generations, commit atomic patches with provenance, and can be
replayed, traced, evaluated and served over HTTP/SSE. AI providers and the
Knowledge RAG stack are independent packages — the core runtime has no hidden
AI dependency.

> **Repository:** [bzdvdn/reactifact_dotnet](https://github.com/bzdvdn/reactifact_dotnet)  
> **Upstream Python project:** [bzdvdn/reactifact](https://github.com/bzdvdn/reactifact)

## Why Reactifact?

- **Typed state, not prompt soup.** Every value in `Context` is a typed artifact
  with an id, version, content hash and provenance links.
- **Reactive flows.** Ports select artifact types and lifecycle events
  (`Created`/`Updated`/`Changed`/`Deleted`); `Where`, `Case<T>`, `Optional`,
  `Many`, `AnyOf` and `Join` compose graphs without callback spaghetti.
- **Deterministic and auditable.** A single writer commits patches in stable
  order; `Context.Why` / `Sources` explain an answer and replays verify hashes.
- **Human-in-the-loop built in.** `PendingQuestion` and chat resume handle
  approvals and clarification at flow or tool level.
- **Batteries included.** ASP.NET Core adapter, trace dashboard, CLI, SQLite and
  PostgreSQL stores, structured logging, prompt masking, MCP client/server
  (including `MapMcp` HTTP hosting), guardrails, authorization, online evaluation
  and a knowledge/RAG pipeline.

## Packages

| Package | Description |
| --- | --- |
| `Reactifact` | Core: `Context`, `Artifact<T>`, `Patch`, `Flow` with join ambiguity guards, `Runtime`, provenance, hashing, audit/capture receipts, replay provenance, calibration fixtures, HITL, token/cost budgets, pricing/quota tracking, scenarios, eval datasets, recipes (`PlanExecute`, `MapReduce`, `ReflectionLoop`, `Swarm`), `Source` APIs and `WebSource`. |
| `Reactifact.AI` | Own AI layer: `ILLMProvider`, OpenAI-compatible/Anthropic/Gemini/Ollama providers, image/speech/transcription providers, `ToolLoop` with token/cost/quota accounting, `AccountedLLMProvider`, `AddToolAgent`, `[Tool]`, structured output, LLM judge, resilience. |
| `Reactifact.A2A` | Agent2Agent JSON-RPC 0.3 client (`A2AClient`, `A2AAgentTool`) and remote-agent Flow node with HITL. |
| `Reactifact.A2A.AspNetCore` | ASP.NET Core A2A server router (`MapA2A`, agent card, task store, `input-required` HITL and SSE). |
| `Reactifact.AI.Microsoft` | Optional bridge to `Microsoft.Extensions.AI` (`IChatClient`, `AgentTools`). |
| `Reactifact.AspNetCore` | Minimal API endpoints: `/run`, `/stream` (SSE), canonical chat engine, online-eval endpoints and security conventions. |
| `Reactifact.AspNetCore.Dashboard` | Optional HTML dashboard and pages: `/traces`, `/sessions`, `/hitl`, `/contracts` with their UI JSON APIs, `MapReactifactDashboard`, `MapReactifactTracePages`, `MapReactifactContractsPage`. |
| `Reactifact.Sqlite` | SQLite session and trace stores. |
| `Reactifact.Postgres` | PostgreSQL session, checkpoint, trace and tag stores (core persistence, no AI/knowledge dependency). |
| `Reactifact.Knowledge.Postgres` | PostgreSQL knowledge stores: pgvector index, document archive and job ledger. |
| `Reactifact.Logging` | Human/JSON console logging, rolling file sink, `appsettings`/environment configuration and `LogContext`. |
| `Reactifact.Masking` | Prompt masking with regex/dictionary detectors, placeholders, vault and streaming unmasking. |
| `Reactifact.Masking.Sqlite` | SQLite-backed `SqliteDictionaryDetector` (word normalization/aliases) for applications that need persistent dictionaries. |
| `Reactifact.Sandbox` | Backend-neutral sandbox boundary: typed policies, fake and Docker/Podman backends, `SandboxTool` for isolated command execution. |
| `Reactifact.Knowledge` | RAG pipeline: connectors, extractors (Markdown/HTML/CSV/JSON/XML/PDF/OOXML), chunkers, embedders, indexes, rerank, retrieval eval, bridge sources, skills, job runner/refresher. |
| `Reactifact.Knowledge.Sqlite` | SQLite vector/keyword index, docstore, document archive and job ledger. |
| `Reactifact.Knowledge.AspNetCore` | Reusable `MapKnowledge` ASP.NET Core status page and job endpoints for any app. |
| `Reactifact.Knowledge.Cloud` | S3, Google Cloud Storage and Azure Blob Storage connectors. |
| `Reactifact.Mcp` | MCP client (HTTP/SSE/stdio) and MCP server. |
| `Reactifact.Mcp.AspNetCore` | ASP.NET Core JSON-RPC-over-HTTP mapping for `McpServer`: `MapMcp`, body limits, transport metadata and secure-by-default authorization convention. |
| `Reactifact.Cli` | `reactifact` .NET tool: `run`, `contracts`, `traces`, `scenario`, `skills list/show/install` (core + SQLite + logging only). |
| `Reactifact.Knowledge.Cli` | `reactifact-knowledge` .NET tool: `sync`, `jobs` with SQLite/PostgreSQL job ledgers. |
| `Reactifact.Generators` | Roslyn source generator binding `[Node]` methods without reflection. |
| `Reactifact.Hosting` | `Microsoft.Extensions.DependencyInjection`/Options integration: `AddReactifact(...)` registers `Application` and frozen `RuntimeResources`, uses the host `IServiceProvider` for `[FromService]`, optional trace store/resource callback, and `AddReactifactOutboxWorker(...)` hosted outbox relay. |
| `Reactifact.Templates` | `dotnet new` templates: `reactifact-agent` (typed console agent) and `reactifact-web` (ASP.NET Core chat + dashboard via `AddReactifact`). |

### Package maturity

Before 1.0, packages are grouped by stability expectations rather than by
version number (all packages still share one version):

| Maturity | Packages | Contract |
| --- | --- | --- |
| **Core / stable candidate** | `Reactifact`, `Reactifact.Generators` | Public API approval-tested; breaking changes only in 0.x minor releases and documented in `CHANGELOG.md`. |
| **Supported integrations (beta)** | `Reactifact.AspNetCore`, `Reactifact.AspNetCore.Dashboard`, `Reactifact.Hosting`, `Reactifact.Sqlite`, `Reactifact.Postgres`, `Reactifact.AI`, `Reactifact.AI.Microsoft`, `Reactifact.Logging`, `Reactifact.Masking`, `Reactifact.Masking.Sqlite`, `Reactifact.Mcp`, `Reactifact.Mcp.AspNetCore`, `Reactifact.Sandbox`, `Reactifact.A2A`, `Reactifact.A2A.AspNetCore` | API may still change based on host/ecosystem feedback; covered by unit/integration tests and public API snapshots. |
| **Knowledge & tooling (beta)** | `Reactifact.Knowledge`, `Reactifact.Knowledge.Sqlite`, `Reactifact.Knowledge.Postgres`, `Reactifact.Knowledge.AspNetCore`, `Reactifact.Knowledge.Cloud`, `Reactifact.Knowledge.Cli`, `Reactifact.Cli`, `Reactifact.Templates` | Larger surface with external connectors/providers; treat connector coverage as contract-tested and pin versions in production. |

See [`docs/adr/0002-transactional-context-mutations.md`](docs/adr/0002-transactional-context-mutations.md)
for the patch/storage model,
[`docs/adr/0003-package-maturity-and-ai-strategy.md`](docs/adr/0003-package-maturity-and-ai-strategy.md)
for the stability and AI-abstraction policy and
[`docs/adr/0004-extract-aspnetcore-dashboard.md`](docs/adr/0004-extract-aspnetcore-dashboard.md)
for the optional dashboard package boundary and
[`docs/adr/0005-node-authoring-style.md`](docs/adr/0005-node-authoring-style.md)
for typed `[Node]` methods versus the low-level `NodeContext` escape hatch.

## Quick start

Start from a template (typed `[Node]` steps, source generator, offline-friendly):

```bash
dotnet new install Reactifact.Templates
dotnet new reactifact-agent -n MyAgent
dotnet run --project MyAgent
# or a web chat + dashboard:
dotnet new reactifact-web -n MyWebAgent
dotnet run --project MyWebAgent
```

Or wire a flow yourself — the canonical style is a typed `[Node]` method
bound by `Reactifact.Generators`:

```csharp
using Reactifact;

var flow = new Flow("qa");
var question = flow.Input<Question>();
var answer = flow.Node<Answer>("answer", Steps.BuildAnswer, Inputs.Of(("question", question)));
flow.Output(answer);

var app = flow.BuildApplication(new RunConfig { Traces = true });
var result = await app.RunAsync(new Question("why did spend jump in q2?"));

Console.WriteLine(result.Require<Answer>().Data.Text);
Console.WriteLine(result.Hash);

public sealed record Question(string Text);
public sealed record Answer(string Text);

public static class Steps
{
    [Node]
    public static Linked<Answer> BuildAnswer(Question question) =>
        new(new Answer(question.Text.ToUpperInvariant()), id: "answer:main");
}
```

`[Node]` methods can inject typed inputs (`Artifact<T>`, payloads, lists) and
collaborators such as `Progress`, `Changes`, `Human<T>`, `Outbox`,
`IReadOnlyContext`, `RuntimeResources` and `[FromService]` services; return
`T`/`T?`/`Linked<T>`/`Updated<T>`/`NodeOutput<T>`. `NodeContext<T>` remains the
low-level escape hatch for dynamic/generic nodes and inline lambdas.

For ASP.NET Core apps, `Reactifact.Hosting` registers the application in
standard DI:

```csharp
builder.Services.AddReactifact(options =>
{
    options.Flow = flow;
    options.RunConfig = new RunConfig { Traces = true };
});
var app = builder.Build();
app.MapReactifactChat(app.Services.GetRequiredService<Application>(), new ReactifactChatOptions
{
    SeedFactory = message => new Question(message),
    ReplyFactory = result => result.Context.Latest<Answer>()?.Data.Text ?? "No answer.",
});
```

Run the offline demo and tests:

```bash
dotnet run --project examples/Reactifact.Demo
dotnet test
```

## Agent skills

Reactifact ships a versioned `SKILL.md` pack for coding agents (OpenCode,
Claude Code, Codex, Cursor, Gemini CLI, GitHub Copilot, …) in `skills/`,
embedded in the `reactifact` CLI tool. The installed skills match the tool
version and teach the canonical .NET style (`[Node]` + source generator,
`Flow`/artifacts/provenance, `AddReactifact`, testing/eval/hosting).

```bash
dotnet tool install --global Reactifact.Cli --prerelease
reactifact skills list
reactifact skills install                  # .agents/skills
reactifact skills install --target both    # .agents + .claude
reactifact skills show reactifact          # entry point skill
```

See [`docs/en/skills.md`](docs/en/skills.md) / [`docs/ru/skills.md`](docs/ru/skills.md)
for the skill list and troubleshooting.

## Web examples

| Example | Port | Command | Highlights |
| --- | --- | --- | --- |
| `Reactifact.Demo` | — | `dotnet run --project examples/Reactifact.Demo` | Reproducible cited finance answer |
| `Reactifact.Support` | 5080 | `dotnet run --project examples/Reactifact.Support -- web` | Refund agent, approval HITL, trace UI |
| `Reactifact.ChatMcp` | 5084 | `dotnet run --project examples/Reactifact.ChatMcp -- web` | Chat + MCP server in one process, two scoped trace dashboards |
| `Reactifact.DevOps` | 5081 | `dotnet run --project examples/Reactifact.DevOps -- web` | Multi-agent tools, guardrails/authz, memory, online eval, branches |
| `Reactifact.Knowledge` | 5082 | `dotnet run --project examples/Reactifact.Knowledge -- web` | Research/evidence/claims, calculation, `/knowledge/` UI, SSE chat |
| `Reactifact.KnowledgeFormats` | 5085 | `dotnet run --project examples/Reactifact.KnowledgeFormats -- serve` | 8 formats through `SqliteJobLedger` + hybrid RRF + `/knowledge/` status page |
| `Reactifact.KnowledgeBase` | — | `dotnet run --project examples/Reactifact.KnowledgeBase -- --help` | Minimal KB ingest/query CLI |
| `Reactifact.Outbox` | — | `dotnet run --project examples/Reactifact.Outbox` | Seven outbox cases: exactly-once send across retries, merges and replay |
| `Reactifact.Masking` | — | `dotnet run --project examples/Reactifact.Masking` | Prompt masking: placeholders on the wire, restored free-text/typed report |
| `Reactifact.Workspaces` | 5083 | `dotnet run --project examples/Reactifact.Workspaces -- web` | Two apps, one process, shared trace store, scoped dashboards/chats |
| `Reactifact.CodeReview` | — | `dotnet run --project examples/Reactifact.CodeReview -- --demo` | Unified-diff review: parse, deterministic rules + optional LLM findings, linked report |
| `Reactifact.ForkLab` | 5086 | `dotnet run --project examples/Reactifact.ForkLab -- web` | Branching research: depth/breadth strategies, three-way merge/conflict policy, SSE web + Mermaid provenance |
| `Reactifact.Crew` | — | `dotnet run --project examples/Reactifact.Crew` | CrewAI-style sequential policy → decision → reply crew |
| `Reactifact.Tour` | — | `dotnet run --project examples/Reactifact.Tour` | Nineteen compact scenes covering core, HITL, knowledge, time travel, recipes and tools |
| `Reactifact.MedicLab` | 5087 | `dotnet run --project examples/Reactifact.MedicLab -- web` | Competing hypotheses, evidence/claims, scoring, HITL deepening and uncertainty ranking |
| `Reactifact.Repair` | 5088 | `dotnet run --project examples/Reactifact.Repair -- web` | Budget-aware Russian repair planner: catalog pricing, replanning, HITL design/approval and CSV estimate |
| `Reactifact.FinTechAudit` | — | `dotnet run --project examples/Reactifact.FinTechAudit` | Deterministic finance answer with `Audit.BuildReport` receipt and reproducibility check |
| `Reactifact.SandboxExample` | — | `dotnet run --project examples/Reactifact.SandboxExample` | Isolated Python execution via fake or Docker/Podman sandbox backend |
| `Reactifact.StarterApp` | 5000 | `dotnet run --project examples/Reactifact.StarterApp` | One ASP.NET Core app: structured agent, offline RAG, tools, chat and traces |
| `Reactifact.RepoAgent` | — | `dotnet run --project examples/Reactifact.RepoAgent` | Coding agent with destructive commit gated behind human approval |
| `Reactifact.FlowQuickstart` | — | `dotnet run --project examples/Reactifact.FlowQuickstart` | Clean node-first Flow API with typed callables and linked provenance |
| `Reactifact.ApprovalGate` | — | `dotnet run --project examples/Reactifact.ApprovalGate` | Chat approval gate: free-text interpretation, clarification, deploy only on approval |
| `Reactifact.ChatExample` | — | `dotnet run --project examples/Reactifact.ChatExample` | Minimal offline multi-turn echo chat with bounded ChatMemory |
| `Reactifact.ToolLoopPolicy` | — | `dotnet run --project examples/Reactifact.ToolLoopPolicy` | Guarded streamed ToolLoop, observation folding and typed lifecycle events |

Every example is a regular .NET project with `appsettings.json`, optional
`Properties/launchSettings.json` profiles and its own README — see
[`examples/README.md`](examples/README.md).

## Knowledge and RAG

```csharp
using Reactifact.Knowledge;

var pipeline = new KnowledgePipeline(
    new FilesystemConnector("./docs", sourceId: "docs"),
    new HashEmbedder(256),
    extractor: new AutoExtractor(),
    chunker: new SectionsChunker(400, 60),
    index: new MemoryIndex(),
    archive: new InMemoryDocumentArchive());

var report = await pipeline.RunAsync();
var hits = await pipeline.QueryAsync("how to rotate tokens", topK: 5, hybrid: true, maxPerDocument: 1);
```

- Connectors: InMemory, Filesystem, HTTP, GitLab, Confluence, WebSource, S3/GCS/Azure (cloud package).
- Extractors: Markdown, HTML, CSV, JSON, XML, PDF, DOCX, XLSX, PPTX.
- Indexes: Memory, SQLite, PostgreSQL/pgvector, Qdrant (REST), Chroma (HTTP v1).
- Operations: incremental `IDocStore`, archive, `IJobLedger` (SQLite/PostgreSQL),
  `KnowledgeJobRunner`, `KnowledgeRefresher`, CLI `reactifact-knowledge sync|jobs` and
  reusable `MapKnowledge` status/job endpoints.
- Flow recipes: `AddSearchSources`, `AddMaterializeDoc` (optional raw-source
  capture receipts), `IngestStep`, `KnowledgeEval.CasesFromDataset` and
  `SourceSearch` fan-out; `KnowledgePipeline(capture: true)` attaches
  `SourceCapture` metadata to documents, chunks and failures.

## Observability, safety and persistence

- Python-parity `/traces`, `/sessions`, `/hitl` and `/contracts` HTML views plus
  JSON APIs, trace columns, tags/annotations and redaction.
- Structured logging with `LogContext` correlation (`run_id`, `session_id`,
  `generation`, `agent`, `request_id`) via `Reactifact.Logging`.
- Guardrails, `PermissionPolicy`/`IAuthorizer`, prompt masking, outbox retry,
  budgets, cancellation and `ScenarioLab` regression scenarios.
- Audit receipts with canonicalization tags, capture verification/attestation
  collision flags, replay provenance, join ambiguity replay handles and fixture
  calibration (`FixtureManifest`, `CalibrationReport`).
- SQLite/PostgreSQL persistence for sessions, checkpoints and traces; replay
  verification; `Context.Branch`/`Merge` with per-type conflict resolvers.

## Documentation

Full documentation is available in two languages:

- **English:** [`docs/en/README.md`](docs/en/README.md)
- **Русский:** [`docs/ru/README.md`](docs/ru/README.md)

AOT/trimming status: [`docs/en/aot-and-trimming.md`](docs/en/aot-and-trimming.md) ·
[`docs/ru/aot-and-trimming.md`](docs/ru/aot-and-trimming.md)

Popular pages: [Getting started](docs/en/getting-started.md) ·
[Core concepts](docs/en/core-concepts.md) ·
[Knowledge](docs/en/knowledge.md) ·
[Web & ASP.NET Core](docs/en/web-and-aspnet.md) ·
[Observability](docs/en/observability.md) ·
[CLI](docs/en/cli.md) ·
[Python parity](docs/en/python-parity.md)

## Build, test and format

Requires [.NET SDK 10.0](https://dotnet.microsoft.com/download) (`global.json`
pins `10.0.116` with `rollForward: latestFeature`).

```bash
dotnet build Reactifact.slnx
dotnet format Reactifact.slnx --verify-no-changes --no-restore
dotnet test tests/Reactifact.Tests/Reactifact.Tests.csproj
dotnet test tests/Reactifact.Tests/Reactifact.Tests.csproj --collect:"XPlat Code Coverage" --results-directory TestResults
python3 scripts/check_coverage.py TestResults --min-line 75 --min-branch 60 \
  --min-package-line 50 --min-package-branch 35 --postgres-min-line 30 --postgres-min-branch 20 \
  --ratchet scripts/coverage-baseline.json
dotnet run --project benchmarks/Reactifact.Benchmarks -c Release -- --iterations 500 --check
bash scripts/check_templates.sh
bash scripts/check_packages.sh
```

The test suite covers 630 tests including public API approval for all published
runtime packages, trace UI, CLI,
examples, knowledge/SQLite/Postgres integration hooks, parallel/online eval,
LLM judge, token/cost/quota accounting, audit/capture/replay receipts,
calibration, join ambiguity guards, recipes, sandbox, A2A/media/video providers
and DevOps scenarios. CI runs PostgreSQL with pgvector, and the release workflow packs
all packages plus the `reactifact` tool and `.snupkg` symbol packages. Update the approved public API intentionally with:

```bash
UPDATE_PUBLIC_API=1 dotnet test --filter PublicApiTests
```

Optional PostgreSQL integration tests use `REACTIFACT_TEST_POSTGRES` (for
example `Host=127.0.0.1;Port=55432;Username=postgres;Database=postgres`).

## Repository layout

```text
src/                 framework packages (core, AI, web, stores, knowledge, CLI, …)
skills/              coding-agent SKILL.md pack embedded in Reactifact.Cli
examples/            runnable .NET examples with READMEs and launch profiles
tests/Reactifact.Tests/  xUnit test suite
docs/en/, docs/ru/   bilingual documentation
docs/adr/            architecture decision records
```

## Python parity and status

Reactifact for .NET **0.1.0-rc.1** is the first public release candidate of the
.NET adaptation. It tracks the Python v0.46 feature set with v0.47 AI
production hardening, v0.48 recipe/example parity, v0.49 remaining examples,
v0.50 A2A/media providers, v0.51 video/small examples, v0.52 capture/audit/
calibration hardening and v0.53 join ambiguity/replay guards; post-RC parity
work adds `MapMcp`/`Reactifact.ChatMcp`, interactive `MedicLab`/`Repair` web+chat
HITL, `ForkLab` SSE web + Mermaid, `KnowledgeFormats` serve and `Workspaces`
admin/PostgreSQL traces: typed runtime,
provenance/replay, AI tool loop/HITL, token/cost/quota accounting, LLM judge,
parallel eval with JSON/JSONL datasets, `PlanExecute`/`MapReduce`/
`ReflectionLoop`/`Swarm` recipes, sandboxed tools, ASP.NET Core web/SSE/traces,
persistence/logging/masking/MCP, knowledge pipeline with job ledger,
PostgreSQL/pgvector, GitLab/Confluence/cloud connectors, PDF/Office extractors,
Qdrant/Chroma adapters, online evaluation, branch/merge and workspace-scoped hosts.

See [CHANGELOG.md](CHANGELOG.md) for release highlights, [Python parity](docs/en/python-parity.md) for the mapping table and design
differences, and the [parity matrix](docs/en/parity-matrix.md) for the pinned upstream baseline and per-area status.

## Contributing

Contributions are welcome — see [`docs/en/contributing.md`](docs/en/contributing.md).
Please run build, format check and tests before opening a pull request.

## License

[MIT](LICENSE) © bzdvdn
