# Reactifact.RepoAgent

An LLM + tools coding agent over a tiny repository. Safe tools (`read_file`,
`run_tests`) run immediately; `git_commit` is declared destructive and
requires approval, so the runtime turns that decision into a
`PendingQuestion(kind=approval)` and executes the commit only after a human
approves (`ToolApprovalAnswer`). A denied call never runs, and the local tools
record commits in memory — no network and no real git.

## Run

```bash
dotnet run --project examples/Reactifact.RepoAgent
dotnet run --project examples/Reactifact.RepoAgent -- --json
dotnet run --project examples/Reactifact.RepoAgent -- --deny
```

The offline scripted provider (`FakeLLMProvider`) drives two scenarios:
safe test run without approval, then destructive commit paused before executing
and resumed after approval (or denied).
