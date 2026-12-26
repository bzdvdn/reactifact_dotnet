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

The example follows the Python upstream split: models, flow assembly, step
functions, domain helpers, guardrails and transports live in separate folders
(all keep the `Reactifact.DevOps` namespace for simple imports).

| Path | Role |
| --- | --- |
| `Models/` | Chat/routing records (`ChatModels.cs`), tool payloads (`ToolModels.cs`), specialist reports (`ReportModels.cs`), demo records (`DemoModels.cs`). |
| `Flow/Flow.cs` | Flow assembly (`BuildApplication`, `BuildAgentFlow`, `BuildFallbackFlow`, `BuildRouteFlow`, routing/finish wiring) and artifact registration. |
| `Steps/` | `[Node]` step functions: `RouteStep`, `ReportSteps`, `InvestigationSteps`, `RenderStep`, `MemoryStep`, plus shared tool-agent options/goals. |
| `Domain/Domain.cs` | Pure report builders and deterministic investigation fallbacks. |
| `Routing/Router.cs` | Keyword routing and structured LLM routing with fallback. |
| `Prompts/Prompts.cs` | Router and specialist system prompts. |
| `Tools/` | Client interfaces and simulated clients (`Clients.cs`) plus `[Tool]` adapters for k8s, GitLab and Ansible (`K8sTools.cs`, `GitLabTools.cs`, `AnsibleTools.cs`). |
| `Guardrails/` | Guardrail policy, `ProductionChangeGuardrail`, `SecretRedactionGuardrail` and payload helper. |
| `Policy/Policy.cs` | Demo principals and `PermissionPolicy`. |
| `Resources/Resources.cs` | Per-user resource composition. |
| `Chat/Chat.cs`, `Chat/Assistant.cs` | Chat hooks (seed/reply/state/pending answers) and shared assistant/chat wiring. |
| `Web/Server.cs` + partials | ASP.NET Core host, HTTP/SSE handlers and appsettings/LLM configuration. |
| `Console/Cli.cs` | CLI modes and terminal chat loop (called by minimal `Program.cs`). |
| `Eval/OnlineEval.cs` | Online evaluators, config and demo. |
| `Demos/` | Branch/merge, guardrail-safety and tool-catalog walkthroughs. |
| `Web/templates/index.html` | Static chat UI. |

## Configuration

`appsettings.json` is loaded automatically; `appsettings.example.json` shows
`Reactifact:AI` and JSON/file logging configuration. Copy `.env.example` to
`.env` to provide an OpenRouter/OpenAI key. Without a key the deterministic
fallback specialists answer the demo requests.
