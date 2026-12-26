# Reactifact.SandboxExample

Backend-neutral isolated code execution: a typed `Flow` writes a Python snippet
into a fresh sandbox, runs `/workspace/task.py`, closes the sandbox and returns
a typed `CodeResult` with parsed JSON output. There is no fallback to running
the snippet in-process.

## Run

```bash
# deterministic fake backend (offline)
dotnet run --project examples/Reactifact.SandboxExample
dotnet run --project examples/Reactifact.SandboxExample -- --json

# real isolation through Docker/Podman CLI
dotnet run --project examples/Reactifact.SandboxExample -- --backend docker --runtime docker --image python:3.12-slim
```

The fake backend returns a canned compound-growth JSON result for the default
script; tests use `FakeSandboxBackend(responder: ...)` to inspect files and
argv and verify non-JSON / failing exit-code paths. Docker mode exits `2` with
`Sandbox unavailable` when the runtime CLI is missing.

## Layout

| File | Role |
| --- | --- |
| `Models.cs` | `CodeTask`, `CodeResult`. |
| `SandboxExample.cs` | Flow (`run_code`), `BuildApplication`/`RunTaskAsync`, fake/docker CLI. |
| `Steps/Steps.cs` | Typed `[Node]` sandbox execution step. |
