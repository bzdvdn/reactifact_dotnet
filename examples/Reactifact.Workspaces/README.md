# Reactifact.Workspaces

Two independent Reactifact applications (`research` and `ops`) hosted in one
ASP.NET Core process with one shared trace store and workspace-scoped
dashboards and chats.

```
/research/            research chat UI              (LLM, offline fallback)
/research/traces      only runs with scope="research"
/research/contracts   research pipeline contract
/research/api/chat    chat endpoint for the research workspace
/research/api/...

/ops/                 ops chat UI                   (DevOps HITL/tool assistant)
/ops/traces           only runs with scope="ops"
/ops/contracts        ops pipeline contract
/ops/api/chat         chat endpoint for the ops workspace
/ops/api/...
```

`ScopedTraceStore` wraps the shared stores (in-memory or SQLite when
`--data=<dir>` is set) and filters reads to one workspace scope, so each
dashboard and API only lists its own runs.

## Run

```bash
# deterministic two-domain demo (research + ops, shared trace store)
dotnet run --project examples/Reactifact.Workspaces

# web UI and APIs on http://127.0.0.1:5083
dotnet run --project examples/Reactifact.Workspaces -- web
# or: dotnet run --project examples/Reactifact.Workspaces --launch-profile Web

# custom address and persistent data directory
dotnet run --project examples/Reactifact.Workspaces -- web --url=http://127.0.0.1:5090 --data=.workspaces
```

Without an LLM provider both workspaces still run and answer honestly
(`No model is configured...` for research; deterministic DevOps fallbacks for
ops). Configure `OPENROUTER_API_KEY` or `OPENAI_BASE_URL` + `OPENAI_API_KEY`
(optionally `OPENAI_MODEL`) in `.env` to enable the model.

## Web endpoints

- `GET /` — landing page linking both workspaces
- `GET /research/`, `GET /ops/` — workspace chat pages
- `POST /research/api/chat`, `POST /ops/api/chat` (ops accepts `X-User`, default `admin1`)
- `GET /research/traces`, `GET /research/contracts`, `GET /research/api/ui/traces`
- `GET /ops/traces`, `GET /ops/contracts`, `GET /ops/api/ui/traces`
- `GET /health`

## Optional admin + PostgreSQL

Set both `TRACE_USER` and `TRACE_PASSWORD` (or pass `adminUser`/`adminPassword`
to `BuildWebApplication`) to mount the combined `/admin/traces` dashboard
covering both scopes. `/admin/*` requires HTTP Basic credentials; without both
variables the admin routes are not mapped.

Set `TRACES_DSN` or `REACTIFACT_TRACES_POSTGRES` (a `postgresql://...` URI or
Npgsql connection string) to use `PostgresTraceStore` instead of the in-memory
or SQLite trace store; workspace scoping still works through `ScopedTraceStore`.

## Layout

| File | Role |
| --- | --- |
| `Models.cs` | `ResearchQuestion`, `ResearchReply`. |
| `WorkspacesExample.cs` | Research/ops applications, scoped trace columns, chat wiring, web host and CLI demo. |
| `Steps/Steps.cs` | Typed `[Node]` research answer step. |
| `Prompts/Prompts.cs` | Multiline raw-string research workspace prompt. |
| `ScopedTraceStore.cs` | `ITraceStore` view restricted to a workspace scope. |
| `WorkspacesAdmin.cs` | Basic-auth check, `/admin` route helper and PostgreSQL connection-string normalization. |
| `Program.cs` | Entry point. |

## Configuration

`appsettings.json` is loaded automatically for logging. Persistent web data
(`traces.db`, sessions, ops memory) stays in `--data=<dir>` when provided.
