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
```

Fixtures live in `pages/*.md` (pro / contra / neutral). The report ranks by
score, names the best-supported hypothesis and states what remains inconclusive
or refuted — no LLM or network calls are required.

## Layout

| File | Role |
| --- | --- |
| `Models.cs` | `Question`, `Hypothesis`, `Evidence`, `Claim`, `HypothesisRank`, `ResearchReport`. |
| `MedicLabExample.cs` | Reactive generator → investigator → reporter flow, deterministic scoring and CLI. |
| `Steps/Steps.cs` | Typed `[Node]` generator, investigator and reporter steps. |
| `pages/` | Local evidence fixtures. |
