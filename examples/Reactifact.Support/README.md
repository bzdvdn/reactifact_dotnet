# Reactifact.Support

Northstar Support — a typed refund assistant ported from the Python support
example. It combines order lookup, policy retrieval, deterministic refund
decisions, optional LLM phrasing and a manager-approval HITL pause into one
`Flow`.

## Run

```bash
# deterministic CLI scenarios (no API key)
dotnet run --project examples/Reactifact.Support

# web UI on port 5080
dotnet run --project examples/Reactifact.Support -- web
# or: dotnet run --project examples/Reactifact.Support --launch-profile Web

# enable LLM phrasing when an AI provider is configured
dotnet run --project examples/Reactifact.Support -- --llm
```

## Web endpoints

The web host mounts the shared Reactifact ASP.NET Core adapter and chat engine:

- `GET /` — support chat UI
- `POST /chat`, `POST /api/chat`, `POST /api/chat/stream` (SSE)
- `GET /chat/history/{sessionId}`, `GET/DELETE /api/runs/{sessionId}`
- `GET /traces`, `GET /sessions`, `GET /hitl`, `GET /contracts`
- `GET /health`

## Layout

| File | Role |
| --- | --- |
| `Models.cs` | Typed request/order/policy/refund/reply artifacts and `ApprovalDecision`. |
| `Services.cs` | Fake order/policy clients and data loading. |
| `SupportFlow.cs` | Flow assembly: lookup, retrieve, join, decide, approval HITL, reply, finalize. |
| `SupportChat.cs` | Chat reply/state/history adaptation. |
| `SupportServer.cs` | ASP.NET Core host and trace configuration. |
| `Program.cs` | CLI demo and web entry point. |
| `data/` | `orders.json`, `policy.json`, `policy.md` fixtures. |
| `web/index.html` | Static chat UI. |

## Configuration

Copy `.env.example` to `.env` and set a provider key for optional LLM prose.
`appsettings.example.json` shows the `Reactifact:AI` and logging sections; the
shipped `appsettings.json` enables human console logging.
