# Examples

All examples are regular `net10.0` console projects under `examples/` sharing
[`examples/Directory.Build.props`](../../examples/Directory.Build.props). Each
has its own README, `appsettings.json`, optional `.env.example` and launch
profiles where web/chat modes exist.

## Reactifact.Demo

Port of Python `reactifact demo`: computes Q2 cloud spend variance from budget
and transaction CSVs plus a policy document, cites sources, links provenance
and prints the same context hash on re-run.

```bash
dotnet run --project examples/Reactifact.Demo
```

## Reactifact.Support

Northstar refund assistant: `Question → lookup-order (@tool fetch_order) +
retrieve-policy → Join → decide → reply/approval HITL → finalize`. Optional LLM
only rephrases verified facts (fabricated numeric/currency tokens fall back);
decisions carry pre-registered `BLOCK` expectations and an audit receipt
(`GET /api/support/receipt/{sessionId}`/CLI), approvals are bound to the exact
decision hash with algorithm/canonicalization tags and a TTL, use the
business-only `refund:{order_id}` key, and resume through chat with
`Reply.ApprovalState` marking
approved/rejected/stale/expired/unverifiable and
`Reply.ApprovalHashCanonicalization` recording the verifier tag.

```bash
dotnet run --project examples/Reactifact.Support              # CLI scenarios
dotnet run --project examples/Reactifact.Support -- --llm     # LLM phrasing
dotnet run --project examples/Reactifact.Support -- web       # :5080
```

Web routes: `/`, `POST /chat`, `/api/chat`, `/api/chat/stream`, `/api/runs/{sid}`,
`/traces`, `/sessions`, `/hitl`, `/contracts`, `/health`.

## Reactifact.ChatMcp

One process with a typed chat flow and an MCP server: both use the same
deterministic catalog and shared trace store, write separate `chat`/`mcp`
scopes, and mount two dashboards (`/dashboards/chat/traces`,
`/dashboards/mcp/traces`). `MapMcp` serves JSON-RPC over HTTP at `/mcp`;
`McpTraceConfig` records standalone tool-call traces and classifies JSON
`{"error": ...}` tool payloads as trace errors.

```bash
dotnet run --project examples/Reactifact.ChatMcp
dotnet run --project examples/Reactifact.ChatMcp -- web            # :5084
```

## Reactifact.DevOps

Multi-agent DevOps assistant: router → Kubernetes/GitLab/Ansible specialists
(tool agents with HITL clarify/approve, or deterministic fallback), per-user
resources/policy, guardrails, memory, trace columns, SSE web chat, online eval
and branch/merge demo.

```bash
dotnet run --project examples/Reactifact.DevOps
dotnet run --project examples/Reactifact.DevOps -- chat
dotnet run --project examples/Reactifact.DevOps -- web          # :5081
dotnet run --project examples/Reactifact.DevOps -- safety
dotnet run --project examples/Reactifact.DevOps -- catalog
dotnet run --project examples/Reactifact.DevOps -- branches
dotnet run --project examples/Reactifact.DevOps -- online-eval
```

Web routes include chat/run SSE endpoints, `/traces`, `/sessions`, `/hitl`,
`/contracts`, and `POST /api/evals/run`, `GET /api/evals/report|summary`.
`X-User` selects `admin1` (all agents) or `admin2` (denied `ansible`).
`branches` demonstrates reactive fan-in, clean branch merges, trace
branch/parent metadata and per-type conflict resolvers.

## Reactifact.Knowledge

Full knowledge assistant: `[Node]` flow with planner/search/resolver/evidence/
claims/calculation/answer using `Changes`, `Linked`/`Updated` and owner-aware
`Scope`, SQLite stores, skills, retrieval eval, SSE chat and `/knowledge/`
status/jobs UI.

```bash
dotnet run --project examples/Reactifact.Knowledge                 # flagship demo (3580)
dotnet run --project examples/Reactifact.Knowledge -- chat
dotnet run --project examples/Reactifact.Knowledge -- eval
dotnet run --project examples/Reactifact.Knowledge -- web          # :5082
```

Options: `--docs=<dir>`, `--data=<dir>`, `--url=<url>`. Web endpoints include
`/api/chat/stream`, `/api/runs/{sid}`, `/traces`, `/contracts`, `/knowledge/`,
`/api/knowledge/status`, `/api/knowledge/jobs*` (plus `/knowledge/api/knowledge`
aliases). Trace columns show `Question`, `Answer` and full JSON `Sources`.

## Reactifact.KnowledgeFormats

Generates an eight-format corpus (Markdown, CSV, JSON, XML, XLSX, DOCX, PPTX,
PDF) and runs it through `AutoExtractor`, `SectionsChunker`, `SqliteIndex`,
`SqliteDocumentArchive`, `SqliteJobLedger` and `KnowledgeJobRunner`; then runs
a hybrid query and prints the job history.

```bash
dotnet run --project examples/Reactifact.KnowledgeFormats
dotnet run --project examples/Reactifact.KnowledgeFormats -- --json
dotnet run --project examples/Reactifact.KnowledgeFormats -- --data /tmp/formats --reset
dotnet run --project examples/Reactifact.KnowledgeFormats -- serve   # :5085, /knowledge/ + /api/query
```

## Reactifact.KnowledgeBase

Minimal KB CLI port of `examples/knowledge_base/build.py`: index a docs folder
with deterministic embedder and query it.

```bash
dotnet run --project examples/Reactifact.KnowledgeBase -- \
  --docs examples/Reactifact.Knowledge/docs \
  --db .kb/knowledge.db --state .kb/state.json --store json \
  --cache .kb/embeddings.json --query "authentication" --top-k 3
```

## Reactifact.Outbox

Deterministic outbox walkthrough with seven cases: commit → dispatch,
re-derivation, duplicate producers, merged branches, replay/serialization,
failed dispatch → `RetryAction`, and app-owned retrying dispatcher. The step
injects `Outbox` and records a `PendingAction`; no I/O happens inside the node.

```bash
dotnet run --project examples/Reactifact.Outbox
```

## Reactifact.Masking

Masks an employee directory (names via `DictionaryDetector`, emails/phones via
`RegexDetector`) with `MaskingLLM` + `PlaceholderCodec`, shows exactly what the
vendor receives, and prints the restored free-text answer or typed
`EmployeeReport` from `StructuredLLM`. The example verifies that no original
identity/contact value crossed the wire and exits non-zero if a check fails.

```bash
dotnet run --project examples/Reactifact.Masking # free text
dotnet run --project examples/Reactifact.Masking -- --json
dotnet run --project examples/Reactifact.Masking -- --live # configured provider
```

## Reactifact.CodeReview

Unified-diff review agent: `parse_diff` creates one `ChangedFile` per path,
`review_file` combines deterministic rules (`eval`/`exec`, `shell=True`,
hardcoded secrets, bare `except`, `TODO`/`FIXME`, debug `print`) with optional
LLM findings, and `build_report` links the rendered Markdown `ReviewReport` to
every reviewed file.

```bash
dotnet run --project examples/Reactifact.CodeReview -- --demo
dotnet run --project examples/Reactifact.CodeReview -- --demo --json
git diff | dotnet run --project examples/Reactifact.CodeReview
dotnet run --project examples/Reactifact.CodeReview -- --diff changes.diff --instructions "focus on security"
dotnet run --project examples/Reactifact.CodeReview -- --demo --llm
```

## Reactifact.ForkLab

Branching research: the same question runs depth (1 strong finding) and breadth
(3 findings) investigation strategies on separate `Context.Branch` forks, then
merges three-way (with an optional explicit conflict policy) and evaluates the
merged evidence into a synthesized `Answer` linked `supported_by` to all
findings.

```bash
dotnet run --project examples/Reactifact.ForkLab
dotnet run --project examples/Reactifact.ForkLab -- --conflict
dotnet run --project examples/Reactifact.ForkLab -- --question "Why?" --json
dotnet run --project examples/Reactifact.ForkLab -- --llm
dotnet run --project examples/Reactifact.ForkLab -- --mermaid
dotnet run --project examples/Reactifact.ForkLab -- web            # :5086 SSE + Mermaid provenance
```

## Reactifact.Workspaces

Two independent applications (`research` and `ops`) in one ASP.NET Core
process sharing one trace store, with workspace-scoped dashboards and chats via
`ScopedTraceStore` and `MapReactifact`/`MapReactifactChat` path prefixes.

```bash
dotnet run --project examples/Reactifact.Workspaces
dotnet run --project examples/Reactifact.Workspaces -- web          # :5083
dotnet run --project examples/Reactifact.Workspaces -- web --url=http://127.0.0.1:5090 --data=.workspaces
```

Routes: `/` (landing), `/research/`, `/ops/`, scoped `/research/traces`,
`/ops/traces`, `/research/contracts`, `/ops/contracts`, `/research/api/chat`,
`/ops/api/chat` and `/health`. Set `TRACE_USER`/`TRACE_PASSWORD` to enable the
Basic-auth `/admin/traces` combined view; set `TRACES_DSN` (or
`REACTIFACT_TRACES_POSTGRES`) to use `PostgresTraceStore`.

## Reactifact.Crew

CrewAI-style sequential support crew on a typed flow: `check_policy` →
`decide` → `draft_reply`. Decision is deterministic; LLM only phrases the
reply when configured, with honest fallback.

```bash
dotnet run --project examples/Reactifact.Crew
dotnet run --project examples/Reactifact.Crew -- --ticket "refund order 7" --llm
```

## Reactifact.Tour

Nineteen compact offline scenes covering state/versions, reactive fan-out,
durable SQLite session + replay, optional model, resilience, typed HITL,
keyed resources, knowledge retrieval metrics, time travel/fork, progress
events, conflicts/merge, subflow, map-reduce, swarm, replay, experiment,
validation, memory and tool catalog.

```bash
dotnet run --project examples/Reactifact.Tour
dotnet run --project examples/Reactifact.Tour -- --scene map_reduce --json
dotnet run --project examples/Reactifact.Tour -- --json
```

## Reactifact.MedicLab

Evidence-based hypothesis laboratory: one question spawns four hypotheses,
each investigated over `pages/*.md` fixtures with deterministic
support/contradiction/coverage/confidence scoring, then ranked into an
uncertainty report. `chat` and `web` use the interactive flow: after all
hypotheses are evaluated the human can deepen one by index (`0`–`3`/`H3`) or
`stop` for the final report.

```bash
dotnet run --project examples/Reactifact.MedicLab
dotnet run --project examples/Reactifact.MedicLab -- --json
dotnet run --project examples/Reactifact.MedicLab -- chat
dotnet run --project examples/Reactifact.MedicLab -- web            # :5087
```

## Reactifact.Repair

Budget-aware Russian repair planner: parses facts, computes geometry, chooses
a design and plan, prices materials from `data/price.csv`, warns on budget
overflow and replans from the plan stage instead of trimming the total.

```bash
dotnet run --project examples/Reactifact.Repair
dotnet run --project examples/Reactifact.Repair -- --budget 5000
dotnet run --project examples/Reactifact.Repair -- --csv estimate.csv
dotnet run --project examples/Reactifact.Repair -- chat
dotnet run --project examples/Reactifact.Repair -- web            # :5088
```

`chat` and `web` add interactive design choice and final approval HITL; the web
host also serves `/api/runs/{sessionId}/estimate.csv`.

## Reactifact.FinTechAudit

Deterministic finance audit answer over `transactions.csv`, `budget.csv` and
`policy.md`: computed spend/variance, provenance links, raw-source
`SourceCapture` receipts linked to each materialized document, `Audit.BuildReport`
receipt with hash schema/code/model/prompt version markers and capture tables,
and a second run hash check.

```bash
dotnet run --project examples/Reactifact.FinTechAudit
dotnet run --project examples/Reactifact.FinTechAudit -- --brief
dotnet run --project examples/Reactifact.FinTechAudit -- --json
```

## Reactifact.SandboxExample

Writes a Python snippet into a fresh sandbox, runs it, and returns a typed
`CodeResult`; default fake backend works offline, `--backend docker` uses real
Docker/Podman isolation and fails closed if unavailable.

```bash
dotnet run --project examples/Reactifact.SandboxExample
dotnet run --project examples/Reactifact.SandboxExample -- --json
dotnet run --project examples/Reactifact.SandboxExample -- --backend docker --image python:3.12-slim
```

## Reactifact.StarterApp

One ASP.NET Core process: `POST /api/ask` (`agent` structured call, `rag`
offline-capable retrieval with citations, `tools` HITL tool agent),
session-persisted `POST /api/chat`, `/api/provider`, `/api/ready`, `/traces`
and a minimal UI at `/`.

```bash
dotnet run --project examples/Reactifact.StarterApp
curl -s localhost:5000/api/ask -H 'content-type: application/json' -d '{"mode":"rag","question":"how do refunds work?"}'
```

## Reactifact.RepoAgent

Coding agent over a tiny repository: `read_file` and `run_tests` run freely,
while destructive `git_commit` pauses as `PendingQuestion(kind=approval)` and
executes only after `ToolApprovalAnswer`; `--deny` shows the never-executed path.

```bash
dotnet run --project examples/Reactifact.RepoAgent
dotnet run --project examples/Reactifact.RepoAgent -- --json
dotnet run --project examples/Reactifact.RepoAgent -- --deny
```

## Reactifact.FlowQuickstart

Clean node-first Flow quickstart: typed callables `Ticket → check_policy →
decide → draft_reply`, linked provenance and one application run.

```bash
dotnet run --project examples/Reactifact.FlowQuickstart
```

## Reactifact.ApprovalGate

Approval gate in one chat session: free-text approval question interpreted by
`ApprovalInterpreter`, unclear answers keep waiting, and deployment runs only
when approval is explicit.

```bash
dotnet run --project examples/Reactifact.ApprovalGate
```

## Reactifact.ChatExample

Minimal offline multi-turn echo chat: one `ConversationMessage` model shared by
both sides, session persistence and `ChatMemory { Keep = 4 }` pruning.

```bash
dotnet run --project examples/Reactifact.ChatExample
```

## Reactifact.ToolLoopPolicy

Guarded streamed tool loop: deterministic tool calls, `GuardTool` blocking a
destructive delete, observation folding, `OnToolResult` progress and typed
`OnEvent` lifecycle events.

```bash
dotnet run --project examples/Reactifact.ToolLoopPolicy
```

## Launch profiles

Web/chat examples include `Properties/launchSettings.json` profiles (`Demo`,
`Web`, `Chat`, `Eval`, `Branches`, `OnlineEval`; new examples ship `Demo` plus
focused `Json`/`Replan`/`Conflict`/`Llm`/`Web` profiles). Use them from IDEs or:

```bash
dotnet run --project examples/Reactifact.DevOps --launch-profile Web
dotnet run --project examples/Reactifact.Knowledge --launch-profile Web
```
