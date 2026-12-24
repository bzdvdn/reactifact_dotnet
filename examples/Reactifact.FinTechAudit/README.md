# Reactifact.FinTechAudit

An auditable, reproducible finance answer ported from Python
`examples/fintech_audit`: Q2 cloud spend is computed in plain C# from
materialized `transactions.csv` and `budget.csv`, compared against the policy
threshold in `policy.md`, and linked into a portable `Audit.BuildReport`
receipt (provenance, per-artifact hashes, sources, code/model/prompt version
markers, `context_sha256`). Running twice produces the same hash.

## Run

```bash
dotnet run --project examples/Reactifact.FinTechAudit
dotnet run --project examples/Reactifact.FinTechAudit -- --brief
dotnet run --project examples/Reactifact.FinTechAudit -- --json
```

Set `REACTIFACT_CODE_VERSION` to a deployment git SHA to stamp every receipt.
No API key is needed; the model never computes a figure.
