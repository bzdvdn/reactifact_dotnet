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
```

Options: `--text "<запрос>"`, `--budget <руб>`, `--csv <file>`, `--json`.

## Layout

| File | Role |
| --- | --- |
| `Models.cs` | `Project`, `ProjectInfo`, `DesignOption`, `PlanStep`, `Estimate`, `ChatReply`. |
| `RepairServices.cs` | Fact parsing, geometry, catalog search, plan/estimate building, budget warning, CSV export, rollback target. |
| `RepairExample.cs` | Stage-driven reactive flow (`collect → design_choice → plan → estimate → replan/final_approval → assistant`) and CLI. |
| `Steps/Steps.cs` | Typed `[Node]` stages driving the project state machine. |
| `data/price.csv` | Local price catalog. |
