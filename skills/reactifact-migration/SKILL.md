---
name: reactifact-migration
description: Migrate existing .NET agent code to Reactifact — Semantic Kernel plugins/agents/Process Framework, Microsoft Agent Framework agents/workflows, Microsoft.Extensions.AI IChatClient tools, LangChain.NET/LangGraph.NET state graphs and CrewAI-style crews. Provides the concept map, replacement for mutable state/messages, how to keep tools/MCP/A2A, and step-by-step porting. Use when the user mentions those frameworks, wants to port an agent or workflow to Reactifact, or asks how their concepts map to Typed Artifacts/Flow/Node. Not for greenfield Reactifact design (use reactifact).
---

# Migrating .NET agent code to Reactifact

The core shift: keep the domain and tools, replace mutable message state and
imperative orchestration with **typed artifacts in a `Context`** and a `Flow`
whose nodes react to typed ports. Migrate incrementally; do not rewrite prompts
or tool implementations unnecessarily.

## Concept map

| Other framework | Reactifact .NET |
| --- | --- |
| Marker/semantic mutable state, message list, `AgentState` dict | typed artifact records (`Question`, `Evidence`, `Answer`, ...) in `Context`; history via artifacts/`ChatTranscript`/`ChatMemory` or `Chat` sessions |
| `IChatClient` / `Kernel` / `AIAgent` call | `ILLMProvider` (`Reactifact.AI`) or bridge `IChatClient` via `Reactifact.AI.Microsoft`; call inside a `ToolLoop`/`AddToolAgent` recipe or `[Node]` step |
| Kernel plugin / `[KernelFunction]` / `AIFunction` / `[Tool]` | `LLMTools.FromObject` with `[Tool]` methods, `LLMTool`/`LLMToolCatalog`; MCP tools via `Reactifact.Mcp`; A2A via `Reactifact.A2A` |
| `ChatHistory`/memory | `Chat` + `ISessionStore` (InMemory/File/SQLite/Postgres) with `ChatMemory`; long-term `MemoryStore`; artifacts across turns |
| SK Process Framework / MAF workflows / LangGraph `StateGraph` | `Flow` with `Input`/`Watch`, `Node<TOut>(..., Inputs.Of(...))`, ports `.Created().Changed()/...`, `Case<T>`, `AnyOf`, `Join`, `Stage`, `Scope` |
| Conditional edge / router | return a union from a `[Node]` and bind `route.Created.Case<Branch>()`, or `flow.Watch<T>` + `Where(...)` |
| `FunctionInvokingChatClient` loop | `ToolLoop.RunAsync`/`RunEventsAsync`, `flow.AddToolAgent`, `ToolLoopOptions` budgets/policies/approval |
| Human approval/clarify | `Human<TOut>.Ask<TAnswer>`/`ctx.Ask` → `PendingQuestion` + `Context.ResolveQuestion` + `Chat.PendingAnswerFactory`; `AddToolAgent` HITL |
| Retry/fallback/guardrails | `ResilientLLMProvider`, `GuardrailPolicy` (`IGuardrail`), `PermissionPolicy`/`IAuthorizer`, `Budget`, `QuotaTracker`/`Pricer`, `OutboxRetryPolicy` |
| Observability/tracing | `RunConfig { Traces = true, TraceStore = ... }`, `RunTrace`, `ActivitySource`/`Meter` (`ReactifactTelemetry`), `Reactifact.Logging` |
| Eval/CI | `ScenarioLab`, `Replay`, `EvalRunner`, `OnlineEvaluator`, `LLMJudge` |

## Porting recipe

1. **Name the artifacts.** Every state key/message role becomes a typed record
   with stable business meaning; use `[ArtifactType("...")]` if persisted type
   ids must stay stable (default .NET type id is full CLR name).
2. **Isolate tools first.** Keep/adapt tool classes; mark methods `[Tool]`
   (`Name`, `Description`, `Group`, `Tags`, `Destructive`, `RequiresApproval`,
   `Mutating`). Register clients/services on `RuntimeResources` or ASP.NET Core
   DI; use `[Injected]`/`[FromService]` parameters for dependencies instead of
   putting them in JSON schemas.
3. **Turn each orchestration step into a `[Node]` method.** Typed inputs are
   parameters named after `Inputs.Of(...)` keys; side effects use injected
   `Changes`/`Outbox`/`Human<TOut>`; return `T`/`Linked<T>`/`Updated<T>`/
   `NodeOutput<T>`. Keep domain logic pure and testable; avoid `NodeContext`.
4. **Replace graph edges with typed ports.** Sequence is expressed by binding
   outputs to next nodes; parallel fan-out by `AnyOf`/`Join` or multiple ports;
   branches by union return + `Case<T>`/`Where`; digests by `Stage`.
5. **Move prompts into raw strings** (`"""` / `$"""`), providers into
   `LLMSpec`/DI, and tool loops into `ToolLoop`/`AddToolAgent` with `Budget`/
   `Quota`/`Pricer` and HITL gate.
6. **Persist and observe** with `Chat`+`ISessionStore`, `TraceStore`, dashboard;
   **prove determinism** with `ScenarioLab`/`Replay` and a golden/regression test.
7. **Expose HTTP** with `Reactifact.Hosting` `AddReactifact` + `MapReactifactChat`
   / `MapReactifactDashboard` (or `MapReactifact` API-only).

## Coexistence

- `Microsoft.Extensions.AI` `IChatClient` can stay behind
  `Reactifact.AI.Microsoft` (`TracingChatClient`/adapters) while flows move to
  Reactifact; introduce Reactifact for orchestration/state first, then migrate
  providers/tools.
- MCP tools can be consumed via `Reactifact.Mcp` `McpClient` and exposed via
  `McpServer`; A2A via `Reactifact.A2A`/`A2A.AspNetCore`; no need to rewrite
  external protocols.
- Keep a compatibility layer for old message/history types by projecting them
  into artifacts at the boundary (`Chat.HistoryFactory`/`SeedFactory`).

## Pitfalls during migration

- Do not keep a mutable `state` object inside a step or singleton; return
  artifacts so replay/provenance works.
- Do not put every LLM call in one giant `NodeContext` lambda; break into
  `[Node]` steps with typed artifacts.
- Do not evaluate arithmetic/policy in the model; deterministic domain code
  computes numbers and decisions, the model only phrases or extracts.
- Check `REACTIFACT001` and missing `Inputs.Of` bindings at build time; add
  `Reactifact.Generators` to the project.
- Preserve approval safety: mark destructive/mutating tools and require typed
  approval bound to decision hash/TTL for regulated flows.
