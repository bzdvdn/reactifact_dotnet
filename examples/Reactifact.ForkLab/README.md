# Reactifact.ForkLab

One research question, two deterministic investigation strategies running on
separate `Context.Branch` forks, a three-way merge and evaluation over the
merged evidence:

- **depth** — asks one high-quality finding (`doc:overview`, quality 0.90).
- **breadth** — collects three findings (`doc:design`, `doc:field-trial`,
  `doc:spec`).

Both forks edit the same `budget:1` artifact so `--conflict` demonstrates a real
`MergeConflictException` and an explicit policy (keep the depth fork's value).
The merged evidence is ranked by score; `evaluate` links the synthesized
`Answer` to every finding through `supported_by` provenance.

## Run

```bash
dotnet run --project examples/Reactifact.ForkLab
dotnet run --project examples/Reactifact.ForkLab -- --conflict
dotnet run --project examples/Reactifact.ForkLab -- --question "Why?" --topic "HVAC" --json
dotnet run --project examples/Reactifact.ForkLab -- --mermaid  # merged provenance graph
dotnet run --project examples/Reactifact.ForkLab -- --llm   # configured provider

# SSE web app on http://127.0.0.1:5086
dotnet run --project examples/Reactifact.ForkLab -- web
```

The web app streams `status` events, then a `result` event with the answer,
sources, branch splits, version and a Mermaid provenance graph; failures emit an
honest `message` fallback. `--mermaid` also renders the same graph in the CLI
(text or inside `--json`).

Without a model the findings stay verbatim and the answer is deterministic.
`--llm` uses `StructuredLLM` for evidence wording and final synthesis, falling
back to deterministic text if a call fails or returns invalid JSON.

## Layout

| File | Role |
| --- | --- |
| `Models.cs` | `Question`, `SharedBudget`, `Strategy`, `Evidence`, `Review`, `Answer`. |
| `ForkLabExample.cs` | Branch investigation flows, merge/conflict policy, evaluate flow, CLI and result payload. |
| `Steps/Steps.cs` | Typed `[Node]` investigation and synthesis steps. |
| `Prompts/Prompts.cs` | Multiline raw-string prompts for synthesis and rewording. |
| `ForkLabServer.cs` | ASP.NET Core SSE host (`/api/ask/stream`, `/api/health`) + Mermaid renderer + offline UI. |
| `Program.cs` | Entry point. |

## Configuration

`appsettings.json` configures logging. Copy `.env.example` to `.env` and add a
provider key to enable `--llm`.
