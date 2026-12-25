# Benchmarks

Lightweight, dependency-free smoke benchmarks for the core runtime. They use a
fixed workload and report microseconds per operation, operations per second and
allocated bytes per operation (process-wide allocation delta):

```bash
dotnet run --project benchmarks/Reactifact.Benchmarks -c Release -- --iterations 2000
```

The CI runs a small `--iterations 200` smoke pass; use a larger count locally
for meaningful comparisons. Benchmarks are not a substitute for profiling.

Coverage is enforced in CI via `scripts/check_coverage.py` over the Cobertura
report produced by `dotnet test --collect:"XPlat Code Coverage"` (current gate:
75% line, 60% branch).
