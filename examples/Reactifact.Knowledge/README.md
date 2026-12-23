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

| File | Role |
| --- | --- |
| `Models.cs` | `UserQuery`, `ResearchTurn`, `SourceRef`, `TypedDoc`, `Evidence`, `Claim`, `Calculation`, `Answer`, … |
| `KnowledgeFlow.cs` | `[Node]` flow using `Changes`, `Linked<T>`/`Updated<T>` and owner-aware `Scope`. |
| `KnowledgeBackend.cs` | SQLite index/archive/docstore/job ledger backend and lazy `IndexSource`. |
| `KnowledgeAssistant.cs` | Terminal replies, chat seed/state/history and chat builder. |
| `KnowledgeEvalDemo.cs` | Offline retrieval evaluation. |
| `KnowledgeServer.cs` | ASP.NET Core minimal host, SSE chat, knowledge status/jobs, traces and contracts. |
| `Program.cs` | `demo` / `chat` / `eval` / `web` entry point. |
| `docs/` | Sample corpus (guides, pricing, `costs/gpu_usage.csv`). |
| `skills/` | Markdown skills loaded by `SkillLibrary`. |
| `index.html`, `knowledge.html` | Web UI assets. |

## Configuration

Copy `.env.example` to `.env` for an optional LLM provider; without a key the
example still answers using deterministic evidence/answer fallbacks. See
`appsettings.example.json` (project root examples) for logging/AI settings.
Data stays in `.knowledge/` (ignored by git).

## See also

- [Knowledge guide](../../docs/en/knowledge.md)
- [Trace UI and observability](../../docs/en/observability.md)
