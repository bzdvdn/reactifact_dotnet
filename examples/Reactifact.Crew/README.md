# Reactifact.Crew

A small CrewAI-style sequential support crew expressed as a typed `Flow`:
`check_policy` → `decide` → `draft_reply`. Each task's output is a typed
artifact (`PolicyCheck`, `Decision`, `Reply`) in one `Context`; the decision is
deterministic and only the reply phrasing is optionally LLM-generated.

## Run

```bash
dotnet run --project examples/Reactifact.Crew
dotnet run --project examples/Reactifact.Crew -- --ticket "Where is my invoice?"
dotnet run --project examples/Reactifact.Crew -- --llm   # configured provider
```

Without a model the reply is the honest fallback
`Decision: approve. Reason: refund policy covers this request.`
