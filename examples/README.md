# Reactifact .NET examples

Each example is a normal .NET console project that targets `net10.0`. The
projects share `examples/Directory.Build.props`, ship `appsettings.json`, and
the web-capable ones include `Properties/launchSettings.json` profiles so they
open and start in Visual Studio, Rider, VS Code and `dotnet run` the same way.

| Example | Project | What it shows |
| --- | --- | --- |
| [Demo](Reactifact.Demo/README.md) | `examples/Reactifact.Demo` | The reproducible, cited finance answer (`reactifact demo` port): typed `Context`, provenance, hashes and traces with no API key. |
| [DevOps](Reactifact.DevOps/README.md) | `examples/Reactifact.DevOps` | Multi-agent DevOps assistant: router, specialist tool agents, HITL clarify/approve, memory, guardrails/authz, SSE web chat, online evaluation, branch/merge demo. |
| [Support](Reactifact.Support/README.md) | `examples/Reactifact.Support` | Northstar support refund agent: typed flow, approval HITL, guardrails, web chat and trace dashboard. |
| [ChatMcp](Reactifact.ChatMcp/README.md) | `examples/Reactifact.ChatMcp` | Chat + MCP server in one ASP.NET Core process with shared trace store and two scoped dashboards (`chat` / `mcp`). |
| [Knowledge](Reactifact.Knowledge/README.md) | `examples/Reactifact.Knowledge` | Full knowledge assistant: multi-source research flow, evidence/claims, deterministic calculations, skills, retrieval eval, CLI/chat/web UI on port 5082. |
| [KnowledgeBase](Reactifact.KnowledgeBase/README.md) | `examples/Reactifact.KnowledgeBase` | Minimal CLI port of `knowledge_base/build.py`: ingest a docs directory and query the index. |
| [KnowledgeFormats](Reactifact.KnowledgeFormats/README.md) | `examples/Reactifact.KnowledgeFormats` | Multi-format corpus (Markdown, CSV, JSON, XML, XLSX, DOCX, PPTX, PDF) ingested through `KnowledgeJobRunner` + `SqliteJobLedger`, hybrid RRF query and `/knowledge/` web status page. |
| [Outbox](Reactifact.Outbox/README.md) | `examples/Reactifact.Outbox` | Exactly-once side effects recorded as state: commit/dispatch, re-derivation, duplicate producers, branch merges, replay, failure retry and app-owned retry. |
| [Masking](Reactifact.Masking/README.md) | `examples/Reactifact.Masking` | Prompt masking over an employee directory: placeholders on the wire, restored free-text answer and typed `StructuredLLM` report. |
| [Workspaces](Reactifact.Workspaces/README.md) | `examples/Reactifact.Workspaces` | Two independent apps (research + DevOps ops) in one process, shared trace store (memory/SQLite/Postgres), scoped dashboards and optional Basic-auth admin view. |
| [CodeReview](Reactifact.CodeReview/README.md) | `examples/Reactifact.CodeReview` | Unified-diff review agent: parse into `ChangedFile` artifacts, deterministic rules plus optional LLM findings, linked report (Markdown/JSON). |
| [ForkLab](Reactifact.ForkLab/README.md) | `examples/Reactifact.ForkLab` | Branching research: depth vs breadth investigation on `Context.Branch`, three-way merge/conflict policy, synthesis, Mermaid graph and SSE web. |
| [Crew](Reactifact.Crew/README.md) | `examples/Reactifact.Crew` | CrewAI-style sequential support crew: policy check → decision → deterministic/LLM reply. |
| [Tour](Reactifact.Tour/README.md) | `examples/Reactifact.Tour` | Nineteen compact offline scenes covering core primitives, HITL, knowledge, time travel, conflicts, recipes, replay, memory and tool catalog. |
| [MedicLab](Reactifact.MedicLab/README.md) | `examples/Reactifact.MedicLab` | Competing hypotheses over evidence fixtures, deterministic scoring, uncertainty report and interactive HITL deepening via chat/web. |
| [Repair](Reactifact.Repair/README.md) | `examples/Reactifact.Repair` | Budget-aware Russian repair planner: geometry, catalog pricing, replanning, HITL design/approval, chat/web and estimate CSV. |
| [FinTechAudit](Reactifact.FinTechAudit/README.md) | `examples/Reactifact.FinTechAudit` | Deterministic finance answer with provenance, Audit.BuildReport receipt (JSON/Markdown) and reproducible hash. |
| [SandboxExample](Reactifact.SandboxExample/README.md) | `examples/Reactifact.SandboxExample` | Isolated Python execution via fake or Docker/Podman sandbox backend with typed CodeResult. |
| [StarterApp](Reactifact.StarterApp/README.md) | `examples/Reactifact.StarterApp` | Copy-pasteable ASP.NET Core app: structured agent, offline RAG, tools, chat and trace dashboard. |
| [RepoAgent](Reactifact.RepoAgent/README.md) | `examples/Reactifact.RepoAgent` | Coding agent whose destructive git_commit pauses for ToolApprovalAnswer and runs only after approval. |
| [FlowQuickstart](Reactifact.FlowQuickstart/README.md) | `examples/Reactifact.FlowQuickstart` | Clean node-first Flow API with typed callables and linked provenance. |
| [ApprovalGate](Reactifact.ApprovalGate/README.md) | `examples/Reactifact.ApprovalGate` | Chat approval gate: free-text interpretation, clarification and deploy only on approval. |
| [ChatExample](Reactifact.ChatExample/README.md) | `examples/Reactifact.ChatExample` | Offline echo chat with one message model and bounded ChatMemory. |
| [ToolLoopPolicy](Reactifact.ToolLoopPolicy/README.md) | `examples/Reactifact.ToolLoopPolicy` | Guarded streamed ToolLoop with observation folding and typed events. |

## Run

```bash
dotnet run --project examples/Reactifact.Demo
dotnet run --project examples/Reactifact.DevOps -- web
dotnet run --project examples/Reactifact.Support -- web
dotnet run --project examples/Reactifact.ChatMcp -- web
dotnet run --project examples/Reactifact.Knowledge -- web
dotnet run --project examples/Reactifact.KnowledgeFormats
dotnet run --project examples/Reactifact.KnowledgeFormats -- serve
dotnet run --project examples/Reactifact.Outbox
dotnet run --project examples/Reactifact.Masking
dotnet run --project examples/Reactifact.Masking -- --json
dotnet run --project examples/Reactifact.Workspaces
dotnet run --project examples/Reactifact.Workspaces -- web
dotnet run --project examples/Reactifact.CodeReview -- --demo
dotnet run --project examples/Reactifact.ForkLab
dotnet run --project examples/Reactifact.ForkLab -- web
dotnet run --project examples/Reactifact.Crew
dotnet run --project examples/Reactifact.Tour
dotnet run --project examples/Reactifact.MedicLab
dotnet run --project examples/Reactifact.MedicLab -- web
dotnet run --project examples/Reactifact.Repair
dotnet run --project examples/Reactifact.Repair -- web
dotnet run --project examples/Reactifact.FinTechAudit -- --brief
dotnet run --project examples/Reactifact.SandboxExample
dotnet run --project examples/Reactifact.RepoAgent
dotnet run --project examples/Reactifact.StarterApp
dotnet run --project examples/Reactifact.FlowQuickstart
dotnet run --project examples/Reactifact.ApprovalGate
dotnet run --project examples/Reactifact.ChatExample
dotnet run --project examples/Reactifact.ToolLoopPolicy
dotnet run --project examples/Reactifact.KnowledgeBase -- --docs ./docs --query "refunds"
```

Use a launch profile for the web examples when your IDE/`dotnet run` supports it:

```bash
dotnet run --project examples/Reactifact.DevOps --launch-profile Web
dotnet run --project examples/Reactifact.Knowledge --launch-profile Web
dotnet run --project examples/Reactifact.Support --launch-profile Web
dotnet run --project examples/Reactifact.ChatMcp --launch-profile Web
dotnet run --project examples/Reactifact.Workspaces --launch-profile Web
dotnet run --project examples/Reactifact.ForkLab --launch-profile Web
dotnet run --project examples/Reactifact.MedicLab --launch-profile Web
dotnet run --project examples/Reactifact.Repair --launch-profile Web
```

## Configuration

All web examples read `Reactifact:AI` and `Reactifact:Logging` from
`appsettings.json` (or user secrets/environment variables) and load `.env`
through `DotEnv.Load()`. Copy `.env.example` to `.env` and fill in a provider
key only if you want live LLM calls; every example has deterministic fallbacks
that run offline. See each example's README for endpoints and options.
