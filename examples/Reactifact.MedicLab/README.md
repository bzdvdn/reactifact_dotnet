# Reactifact.MedicLab

An evidence-based hypothesis laboratory: one question spawns competing
`Hypothesis` artifacts, each is investigated over local fixture pages (copied
from the Python example), scored deterministically by support/contradiction and
coverage, and ranked into an explicit uncertainty `ResearchReport`.

## Run

```bash
dotnet run --project examples/Reactifact.MedicLab
dotnet run --project examples/Reactifact.MedicLab -- --question "Does vitamin D prevent colds?"
dotnet run --project examples/Reactifact.MedicLab -- --json

# interactive human steering: deepen a hypothesis by number or stop for report
dotnet run --project examples/Reactifact.MedicLab -- chat

# ASP.NET Core chat + traces on http://127.0.0.1:5087
dotnet run --project examples/Reactifact.MedicLab -- web
```

Fixtures live in `pages/*.md` (pro / contra / neutral). The report ranks by
score, names the best-supported hypothesis and states what remains inconclusive
or refuted — no LLM or network calls are required.

The default CLI/deterministic flow reports automatically. `chat` and `web` use
the interactive flow: after all hypotheses are evaluated it asks whether to
deepen one (`0`–`3`, optionally `H`-prefixed) or `stop` for the final report;
deepening reopens that hypothesis for another round with additional evidence.
The web host exposes `/api/chat`, `/api/runs/{sessionId}`, `/traces` and a
minimal UI at `/`.

## Layout

| File | Role |
| --- | --- |
| `Models.cs` | `Question`, `Hypothesis`, `Evidence`, `Claim`, `SteerDecision`, `ReportRequest`, `HypothesisRank`, `ResearchReport`. |
| `MedicLabExample.cs` | Reactive generator → investigator → optional steer → reporter flows, deterministic scoring and CLI/chat/web modes. |
| `Steps/Steps.cs` | Typed `[Node]` generator, investigator, steer/apply-steer, reporter steps and round-aware scoring. |
| `MedicLabChat.cs` | Chat hooks: steering answer parsing, reply/state/history projections. |
| `MedicLabServer.cs` | ASP.NET Core chat + traces host and minimal UI. |
| `pages/` | Local evidence fixtures. |
