# Agent skills

Reactifact ships **Agent Skills** — versioned `SKILL.md` files that coding
agents (OpenCode, Claude Code, Codex, Cursor, Gemini CLI, GitHub Copilot, …)
load on demand to write Reactifact for .NET code the way it is meant to be
written. They live in the repository under `skills/` and are embedded in the
`reactifact` CLI tool, so installed skills always match the tool version you
have.

This matters more than for a typical library: Reactifact's paradigm (typed
versioned artifacts, reactive `Flow` ports, `[Node]` methods + source
generator, provenance, deterministic replay) is unlike mutation-style agent
frameworks, and a model trained on those will otherwise write imperative code
or `NodeContext` lambdas that fight the runtime. The skills encode the mental
model, the .NET canonical style (ADR 0005) and common failure modes.

> Runtime `SkillLibrary` (`Reactifact.Recipes.Skills`) is a separate feature:
> it loads `SKILL.md`-shaped instructions for **agents built with Reactifact**.
> The bundle described here guides **coding agents** while developing an app.

## Install

The `Reactifact.Cli` .NET tool exposes the skills commands:

```bash
dotnet tool install --global Reactifact.Cli --prerelease   # or: dotnet run --project src/Reactifact.Cli -- skills ...
reactifact skills list                      # bundled skills and descriptions
reactifact skills show reactifact           # print one SKILL.md
reactifact skills install                   # -> .agents/skills/
reactifact skills install --target both     # .agents + .claude
reactifact skills install --target opencode # .opencode/skills/
reactifact skills install --target auto     # existing skill dirs, else .agents
reactifact skills install reactifact-agents # one skill
reactifact skills install --to ./docs/skills --force
```

`.agents/skills/` is the portable format read by Codex, Cursor, Gemini CLI,
Copilot and OpenCode; Claude Code also reads `.claude/skills/`, and OpenCode
projects can use `.opencode/skills/`. Commit the installed folder so the whole
team gets the same guidance.

## The skills

| Skill | Use it for |
| --- | --- |
| `reactifact` | Entry point: mental model, three invariants, canonical typed `[Node]` + `Flow` style, quickstart, working loop, contracts (`Wiring`/`Describe`/`Mermaid`/`Validate`), routing table and top mistakes. Read this first. |
| `reactifact-agents` | Flow authoring in depth: ports/lifecycle filters, `Where`/`Debounce`/`Optional`/`Many`/`Unscoped`, union `Case<T>`, `AnyOf`, `Join`, `Scope`, stages, `[Node]` injection matrix, `Changes`/`Effects`, `Linked`/`Updated`, `Human<T>` HITL, `Outbox`, provenance and recipes. |
| `reactifact-llm` | `Reactifact.AI`: providers/`LLMSpec`, `StructuredLLM`, `ToolLoop`, `AddToolAgent`, `[Tool]`, tool policy/approval, budgets/pricer/quota, resilience, raw-string prompts and cost/token accounting. |
| `reactifact-rag` | Query-time retrieval: `ISource`/`SourceRef`, `FileSystemSource`/`CsvSource`/`WebSource`/`IndexSource`, `AddSearchSources`, `AddMaterializeDoc`, citations and `SkillLibrary` runtime instructions. |
| `reactifact-knowledge` | Corpus ingestion and operations: `KnowledgePipeline`, connectors, extractors, chunkers, embedders, indexes (Memory/SQLite/Postgres/pgvector/Qdrant/Chroma), incremental `DocStore`, archive, capture, job ledger, `reactifact-knowledge` CLI and `MapKnowledge`. |
| `reactifact-testing` | Deterministic tests: `ScenarioLab`, stubs/faults, artifact/provenance/outcome assertions, golden snapshots, `FakeLLMProvider`, `Replay`, `TraceScenario`, xUnit and generator/reflection checks. |
| `reactifact-eval` | Quality measurement: `EvalRunner`, JSON/JSONL datasets, `Metrics`, `OnlineEvaluator`, `LLMJudge` and CI quality gates. |
| `reactifact-observability` | Traces and `ITraceStore` (InMemory/SQLite/Postgres), `ActivitySource`/`Meter` via `ReactifactTelemetry`, structured `Reactifact.Logging`/`LogContext`, dashboard, sessions/checkpoints/replay/branch. |
| `reactifact-web` | ASP.NET Core integration: `Reactifact.Hosting` `AddReactifact`, `MapReactifact`/`MapReactifactChat`/`MapReactifactDashboard`, chat/SSE/eval endpoints, ownership/authorization/body limits/redaction and static `Web/templates` UI. |
| `reactifact-migration` | Porting from Semantic Kernel, Microsoft Agent Framework, Microsoft.Extensions.AI, LangChain.NET/LangGraph.NET or CrewAI-style code: concept map, migration recipe and coexistence. |

## If an agent ignores the skills

1. Check that the folder exists in the project the agent opened —
   `skills install` without `--target both` writes only `.agents/skills/`, while
   a Claude Code session reads `.claude/skills/` (`.opencode/skills/` for
   OpenCode).
2. Restart the session after installing; most agents scan skill directories at
   startup.
3. Point at the entry skill explicitly: "use the `reactifact` skill". The
   frontmatter `description` names the triggers (wiring, contracts, `Flow`,
   `[Node]`, provenance, CI gates, and the other symptoms that otherwise send
   an agent to the sources).
4. Keep the installed copy in version control; a stale copy describes an older
   API and is worse than none.

## Structure and validation

Every skill is `skills/<name>/SKILL.md` with YAML frontmatter (`name`,
`description`) followed by the workflow and `.NET`-specific C# snippets. The
repository test suite validates required skill names, frontmatter, docs links,
code fence balance and the `reactifact skills list/show/install` commands.
Keep snippets aligned with the compiled examples and docs; prefer raw multiline
strings (`"""`) for prompts and typed `[Node]` methods over `NodeContext`
lambdas.
