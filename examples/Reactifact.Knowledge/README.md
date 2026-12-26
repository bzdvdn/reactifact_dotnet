# Reactifact.Knowledge

Full knowledge-assistant example ported from Python `examples/knowledge`. A
question flows through research, evidence extraction, claim verification,
optional deterministic spreadsheet calculation, answer building and an
interactive/ SSE chat surface backed by the Python-parity trace UI.

## Run

```bash
# deterministic flagship demo (gpu cost question → Calculation 3580)
dotnet run --project examples/Reactifact.Knowledge

# terminal chat
dotnet run --project examples/Reactifact.Knowledge -- chat

# web UI and APIs on http://127.0.0.1:5082
dotnet run --project examples/Reactifact.Knowledge -- web
# or a launch profile:
dotnet run --project examples/Reactifact.Knowledge --launch-profile Web

# retrieval evaluation (dense vs hybrid recall/MRR/nDCG)
dotnet run --project examples/Reactifact.Knowledge -- eval
```

Options: `--docs=<dir>` overrides the corpus directory, `--data=<dir>` overrides
the local state directory (default `.knowledge/`), `--url=<url>` overrides the
web address.

## Web endpoints

- `GET /`, `GET /knowledge/` — chat UI and `/knowledge/` ingestion status page
- `POST /api/chat`, `POST /api/chat/stream` (SSE)
- `GET/DELETE /api/runs/{sessionId}`
- `GET /traces`, `GET /traces/{id}`, `GET /contracts`
- `GET /api/knowledge/status` (also under `/knowledge/api/knowledge/status`)
- `GET /api/knowledge/jobs`, `GET /api/knowledge/jobs/{id}`,
  `POST /api/knowledge/jobs/{id}/cancel` (also under the `/knowledge` prefix)

Trace list columns show `Question`, `Answer` and `Sources` (full JSON array).

## Layout

The example follows the Python upstream split: models, flow assembly, step
functions (`agents/` in Python), backend/indexing, chat wiring, eval and web
transport live in separate folders (all keep the `Reactifact.KnowledgeExample`
namespace for simple imports).

| Path | Role |
| --- | --- |
| `Models/Models.cs` | `UserQuery`, `ResearchTurn`, `SourceRef`, `TypedDoc`, `Evidence`, `Claim`, `Calculation`, `Answer`, … |
| `Flow/Flow.cs` | Graph assembly with `Changes`, `Linked<T>`/`Updated<T>` and owner-aware `Scope`. |
| `Steps/` | `[Node]` step functions (`PlanStep`, `SearchStep`, `ResolveSteps`, `EvidenceStep`, `ClaimStep`, `CalculateStep`, `EvaluateTurnStep`, `AnswerSteps`), `Common.cs` helpers and `StructuredCompletion.cs`. |
| `Backend/LazyKnowledgeSource.cs`, `Backend/Backend.cs` | SQLite index/archive/docstore/job-ledger backend and lazy `IndexSource`. |
| `Resources/Resources.cs` | Per-turn resource composition (knowledge + CSV sources, skills, LLM). |
| `Chat/Assistant.cs` | Terminal replies, chat seed/state/history and chat builder. |
| `Eval/EvalDemo.cs` | Offline retrieval evaluation. |
| `Web/Server.cs` + partials | ASP.NET Core minimal host, SSE/handlers, assets, config, knowledge status/jobs, traces and contracts. |
| `Console/Cli.cs` | `demo` / `chat` / `eval` / `web` entry modes (minimal `Program.cs`). |
| `docs/` | Sample corpus (guides, pricing, `costs/gpu_usage.csv`). |
| `skills/` | Markdown skills loaded by `SkillLibrary`. |
| `Web/templates/index.html` | Static chat UI. |
| `knowledge.html` | Status page template embedded by `Reactifact.Knowledge.AspNetCore`. |

## Configuration

Copy `.env.example` to `.env` for an optional LLM provider; without a key the
example still answers using deterministic evidence/answer fallbacks. See
`appsettings.example.json` (project root examples) for logging/AI settings.
Data stays in `.knowledge/` (ignored by git).

## See also

- [Knowledge guide](../../docs/en/knowledge.md)
- [Trace UI and observability](../../docs/en/observability.md)
