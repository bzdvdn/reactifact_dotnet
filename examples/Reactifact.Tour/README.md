# Reactifact.Tour

A compact feature tour of Reactifact for .NET: nineteen independent,
deterministic scenes that isolate one primitive each. Runs offline; no web
server or API key is required unless you pass `--llm`.

| Scene | What it shows |
| --- | --- |
| `state` | typed `Draft` artifact versions, update loop, history and checkpoint `At(1)` |
| `reactive` | typed inputs, debounced fan-out, `Many` facts, read-only inputs |
| `durable` | SQLite session save/restart/load, replay verification |
| `model` | optional LLM brief with honest offline fallback (`--llm`) |
| `resilience` | `ResilientLLMProvider` retry after transient failure and wall-clock budget deadline |
| `hitl` | `ctx.Ask<Approval>` question, `ResolveQuestion`, typed publish node |
| `keyed_resources` | `ResourceKey<string>` typed resources and string extras |
| `knowledge` | offline ingestion, hybrid retrieval, retrieval recall/MRR metrics |
| `time_travel` | session checkpoints, `LoadAt`, `Fork` |
| `events` | progress event stream (first/last, custom status, writes, outcome) |
| `conflicts` | optimistic `ArtifactConflict`, branch merge conflict and explicit resolver |
| `subflow` | child `Application` on isolated context with trace and provenance link |
| `map_reduce` | `MapReduce.RunAsync` fan-out, reduce and failure counting |
| `swarm` | `Swarm.RunAsync` handoff chain with provenance and hop limit |
| `replay` | deterministic `Replay.VerifyAsync` hash comparison |
| `experiment` | two flow variants scored on an eval dataset, best variant wins |
| `validate` | static flow validation for good and empty/invalid flows |
| `memory` | namespaced `MemoryStore` recall, cross-namespace isolation and forget |
| `catalog` | `LLMToolCatalog` deferred group loading, search/invoke and metadata |

## Run

```bash
dotnet run --project examples/Reactifact.Tour
dotnet run --project examples/Reactifact.Tour -- --scene state
dotnet run --project examples/Reactifact.Tour -- --scene map_reduce --json
dotnet run --project examples/Reactifact.Tour -- --all --json
dotnet run --project examples/Reactifact.Tour -- --llm --scene model
```

Options: `--scene <name|all>`, `--json`, `--llm`, `--db <sqlite-path>` (for
the durable scene).
