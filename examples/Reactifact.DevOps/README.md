# Reactifact.DevOps

A full DevOps assistant example: a router chooses between Kubernetes, GitLab
and Ansible specialists, each specialist is a real tool-calling agent (or a
deterministic fallback without an LLM), and the runtime enforces guardrails,
authorization, memory recall/write-back, approval/clarify HITL and tracing.

## Run

```bash
# deterministic multi-request demo (no API key)
dotnet run --project examples/Reactifact.DevOps

# terminal chat (LLM agent when configured)
dotnet run --project examples/Reactifact.DevOps -- chat

# web UI and APIs on http://127.0.0.1:5081
dotnet run --project examples/Reactifact.DevOps -- web
# or: dotnet run --project examples/Reactifact.DevOps --launch-profile Web

# focused demos
dotnet run --project examples/Reactifact.DevOps -- safety
dotnet run --project examples/Reactifact.DevOps -- catalog
dotnet run --project examples/Reactifact.DevOps -- branches
dotnet run --project examples/Reactifact.DevOps -- online-eval
```

Options: `--user=<admin1|admin2>`, `--data=<dir>`, `--url=<url>`.

## Web endpoints

- `GET /` — DevOps chat UI (per-user `X-User` header; default `admin1`)
- `POST /chat`, `POST /api/chat`, `POST /api/chat/stream` (SSE)
- `GET /api/runs/{sessionId}`, `GET/DELETE /runs/{sessionId}`, `GET /chat/history/{sessionId}`
- `GET /traces`, `GET /sessions`, `GET /hitl`, `GET /contracts`
- `POST /api/evals/run`, `GET /api/evals/report`, `GET /api/evals/summary`
- `GET /health`, `GET /api/health`

## What it demonstrates

- **Multi-agent routing** with `DevOpsRouter` structured output + fallback.
- **Tools** `kubectl_get`, `kubectl_restart`, `gitlab_search`, `gitlab_pipeline`,
  `ansible_run` with `[Tool]` metadata, approvals and tracing.
- **HITL** clarify and restart approval via `PendingQuestion` and chat resume.
- **Guardrails & authz**: `ProductionChangeGuardrail`, secret redaction,
  `PermissionPolicy` per user (`admin1`/`admin2`).
- **Memory** per-user namespaced `MemoryStore` with outbox dispatch.
- **Online evaluation**: `DevOpsOnlineEval` scores served traces (`routed`,
  `no_errors`, optional strict `routed_to`), tags `eval`/`eval:failed`, and is
  mounted under `/api/evals/*`.
- **Branches**: `DevOpsBranchesDemo` shows reactive fan-in, plan/investigate/
  merge/compose on `Context.Branch`, trace branch/parent metadata and conflict
  resolution via per-type merge resolvers.

## Layout

| File | Role |
| --- | --- |
| `Models.cs` | Domain records for messages, problems, reports, tool results and branch notes. |
| `Clients.cs` | Client interfaces and in-memory fakes. |
| `DevOpsDomain.cs` | Pure domain helpers and deterministic investigation fallbacks. |
| `DevOpsFlow.cs` | Flow assembly (`BuildApplication`, `BuildRouteFlow`, agent/fallback flows). |
| `DevOpsRouter.cs`, `Prompts.cs` | Routing and prompt text. |
| `DevOpsK8sTools.cs`, `DevOpsGitLabTools.cs`, `DevOpsAnsibleTools.cs` | `[Tool]` adapters. |
| `DevOpsGuardrails.cs`, `ProductionChangeGuardrail.cs`, `SecretRedactionGuardrail.cs` | Guardrail policy and examples. |
| `DevOpsPolicy.cs`, `DevOpsResources.cs` | Principals, permissions, resources/DI wiring. |
| `DevOpsChat.cs` | Chat seeding, replies, state and history. |
| `DevOpsServer.cs` | ASP.NET Core host, per-user app/chat cache, trace columns/UI, eval endpoints. |
| `DevOpsBranchesDemo.cs` | Branch/merge walkthrough and scenarios. |
| `DevOpsOnlineEval.cs` | Online evaluators, config and demo. |
| `DevOpsSafetyDemo.cs`, `DevOpsCatalogDemo.cs` | Focused guardrail and tool-catalog demos. |
| `Program.cs` | CLI modes and web entry point. |
| `web/index.html` | Static chat UI. |

## Configuration

`appsettings.json` is loaded automatically; `appsettings.example.json` shows
`Reactifact:AI` and JSON/file logging configuration. Copy `.env.example` to
`.env` to provide an OpenRouter/OpenAI key. Without a key the deterministic
fallback specialists answer the demo requests.
