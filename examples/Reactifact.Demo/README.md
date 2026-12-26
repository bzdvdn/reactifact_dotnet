# Reactifact.Demo

A clean-room port of the Python `reactifact demo`: one auditable finance answer
computed and cited without any API key.

The pipeline reads a budget CSV, a transactions CSV and a policy Markdown
document, computes the Q2 cloud spend and variance deterministically, attaches
citations and provenance links, and renders the same answer on every run with
the same context hash.

## Run

```bash
dotnet run --project examples/Reactifact.Demo
```

Expected highlights:

```text
answer   Q2 cloud spend was $45,000 against a $40,000 budget (+12.5%) …
citations budget.csv, transactions.csv, policy.md
re-run         identical ✓
trace          3 spans · 4 generations · … ms
```

## Layout

| File | Role |
| --- | --- |
| `DemoPipeline.cs` | Domain records (`Question`, `Spend`, `Variance`, `Answer`), source text and `Flow` assembly. |
| `Steps/Steps.cs` | Typed `[Node]` steps: spend aggregation, variance and cited answer. |
| `Program.cs` | Runs the flow twice and prints answer, computed values, citations, provenance and trace summary. |
| `Properties/launchSettings.json` | `Demo` launch profile. |

## See also

- [Core concepts](../../docs/en/core-concepts.md)
- [Getting started](../../docs/en/getting-started.md)
