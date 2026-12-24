# Reactifact.CodeReview

A code-review agent over a unified diff. `parse_diff` turns the diff into
`ChangedFile` artifacts, `review_file` runs deterministic rules (with optional
`--llm` review findings merged in), and `build_report` aggregates findings into
a Markdown `ReviewReport` linked to every reviewed file.

## Run

```bash
dotnet run --project examples/Reactifact.CodeReview -- --demo
dotnet run --project examples/Reactifact.CodeReview -- --demo --json
git diff | dotnet run --project examples/Reactifact.CodeReview
dotnet run --project examples/Reactifact.CodeReview -- --diff changes.diff --instructions "focus on security"
dotnet run --project examples/Reactifact.CodeReview -- --demo --llm   # configured provider
```

Rules cover `eval`/`exec`, `shell=True`, hardcoded secrets, bare `except`,
TODO/FIXME and debug `print`, producing error/warning/info findings with file
and added-line locations.
