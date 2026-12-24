# Reactifact.StarterApp

A copy-pasteable ASP.NET Core app covering four typed shapes in one process:

| Endpoint | Mode | Wiring |
| --- | --- | --- |
| `POST /api/ask` | `agent` | structured LLM call (`StructuredLLM`) with offline fallback |
| `POST /api/ask` | `rag` | `AddSearchSources` → `AddMaterializeDoc` → answer with citations; works offline from `knowledge/` |
| `POST /api/ask` | `tools` | HITL-capable `AddToolAgent` with the `add` tool |
| `POST /api/chat` | chat | session-persisted `Chat` via `MapReactifactChat` |
| `GET /traces` | traces | shared trace dashboard (`MapReactifactTracePages`) |
| `GET /api/provider`, `GET /api/ready` | health | provider mode and readiness JSON |

## Run

```bash
dotnet run --project examples/Reactifact.StarterApp
# open http://127.0.0.1:5000  (UI) and /traces

curl -s localhost:5000/api/provider
curl -s localhost:5000/api/ask -H 'content-type: application/json' \
  -d '{"mode":"rag","question":"how do refunds work?"}'
curl -s localhost:5000/api/chat -H 'content-type: application/json' \
  -d '{"message":"hello","session_id":"demo"}'
```

Works with no key: `agent`/`chat` return an honest offline reply and `rag`
answers from `knowledge/` with citations. Set `OPENROUTER_API_KEY` or
`OPENAI_BASE_URL` + `OPENAI_API_KEY` in `.env` for live model calls.
Options: `--url <url>`, `--data <dir>` (SQLite traces + file sessions).
