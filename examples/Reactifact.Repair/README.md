# Reactifact.Repair

Budget-aware repair planner ported from Python `examples/repair`: parses
Russian project facts deterministically (`room type`, area, ceiling height,
style, budget), computes geometry, selects a design option, builds a staged
repair plan, prices materials from `data/price.csv`, warns on budget overflow
and **replans from the plan stage** instead of silently shrinking the total.
It is LLM-free and fully deterministic.

## Run

```bash
dotnet run --project examples/Reactifact.Repair
dotnet run --project examples/Reactifact.Repair -- --json
dotnet run --project examples/Reactifact.Repair -- --budget 5000
dotnet run --project examples/Reactifact.Repair -- --csv estimate.csv

# interactive design choice + approval HITL
dotnet run --project examples/Reactifact.Repair -- chat

# ASP.NET Core chat + traces + estimate CSV on http://127.0.0.1:5088
dotnet run --project examples/Reactifact.Repair -- web
```

Options: `--text "<запрос>"`, `--budget <руб>`, `--csv <file>`, `--json`.

The default mode stays deterministic and auto-approves. `chat` and `web` use
the interactive flow: after collecting facts it asks to pick a design option
(number), then after planning/estimating it asks to approve the plan (`да`/`нет`).
The web host exposes `/api/chat`, `/api/runs/{sessionId}/estimate.csv` (approved
project estimate as semicolon-separated UTF-8 CSV), `/traces` and a minimal UI.

## Layout

| File | Role |
| --- | --- |
| `Models.cs` | `Project`, `ProjectInfo`, `DesignOption`, `PlanStep`, `Estimate`, `ChatReply`, `DesignChoice`, `ApprovalDecision`. |
| `RepairServices.cs` | Fact parsing, geometry, catalog search, plan/estimate building, budget warning, CSV export, rollback target. |
| `RepairExample.cs` | Stage-driven reactive flow (`collect → design_choice → plan → estimate → replan/final_approval → assistant`), interactive flow and CLI/chat/web modes. |
| `Steps/Steps.cs` | Typed `[Node]` stages driving the project state machine, including interactive design/approval HITL steps. |
| `RepairChat.cs` | Chat hooks: design/approval answer parsing, reply/state/history projections. |
| `RepairServer.cs` | ASP.NET Core chat + trace host and estimate CSV endpoint. |
| `data/price.csv` | Local price catalog. |
