# Contributing

Thank you for improving Reactifact for .NET.

## Repository conventions

- **One public type per file**, XML documentation on every public member
  (CS1591 is an error via `GenerateDocumentationFile`).
- `Nullable` enabled and `TreatWarningsAsErrors=true`; built-in .NET analyzers
  and `.editorconfig` enforce style.
- Keep the core `Reactifact` package free of AI/database dependencies; place
  integrations in their focused packages.
- Match existing naming: records for domain payloads, `ValueTask`/`Task`
  async APIs, `I*` interfaces, `*Extensions` for flow recipes.
- Examples are normal .NET projects under `examples/` with README and
  `appsettings.json` (and launch profiles for web modes).

## Quality gates

Run before opening a pull request:

```bash
dotnet build Reactifact.slnx
dotnet format Reactifact.slnx --verify-no-changes --no-restore
dotnet test tests/Reactifact.Tests/Reactifact.Tests.csproj
```

For formatter changes apply `dotnet format Reactifact.slnx --no-restore`.

### Public API snapshot

The core assembly’s exported surface is approved in
`tests/Reactifact.Tests/PublicApi.approved.txt`. Intentional API changes update
the snapshot explicitly:

```bash
UPDATE_PUBLIC_API=1 dotnet test --filter PublicApiTests
```

Review the diff to confirm the change is intentional and documented.

### PostgreSQL integration tests

CI and the release workflow start `pgvector/pgvector:pg16` and set
`REACTIFACT_TEST_POSTGRES`, so pgvector search tests run for real. Locally set it
to run persistence/knowledge PostgreSQL tests; without it they return early:

```bash
REACTIFACT_TEST_POSTGRES="Host=127.0.0.1;Port=55432;Username=postgres;Database=postgres" \
  dotnet test --filter "FullyQualifiedName~Postgres"
```

`PgVectorIndex` tests additionally require the `vector` extension to be
available; otherwise they skip gracefully.

## Adding a package or example

1. Create the `.csproj` with the standard metadata (Version, PackageId,
   Description, Authors, License, RepositoryUrl pointing to
   `https://github.com/bzdvdn/reactifact_dotnet`, PackageTags).
2. Add it to both `Reactifact.sln` and `Reactifact.slnx` using `dotnet sln add`.
3. Add tests to `tests/Reactifact.Tests` and reference it from the test
   project.
4. Document it in `README.md` and in `docs/en/` + `docs/ru/`.
5. Verify `dotnet pack Reactifact.slnx -c Release` succeeds (source-generator
   packages are analyzer-only; other packages embed the root README).

The `release` GitHub Actions workflow (manual or `v*` tags) runs build/format/
tests with PostgreSQL/pgvector, packs every package plus the `reactifact` tool
into `artifacts/`, and pushes to NuGet when the `NUGET_API_KEY` secret is set.

## Commit style

Use conventional-style prefixes (`feat`, `fix`, `docs`, `test`, `refactor`,
`chore`) and logical milestones with build/format/tests green.

## License

By contributing you agree that your contributions are licensed under the MIT
License.

## Coverage and benchmarks

CI enforces Cobertura coverage thresholds with `python3 scripts/check_coverage.py
TestResults --min-line 75 --min-branch 60` and runs a smoke pass of
`benchmarks/Reactifact.Benchmarks`. Run them locally after changes:

```bash
dotnet test tests/Reactifact.Tests/Reactifact.Tests.csproj --collect:"XPlat Code Coverage" --results-directory TestResults
python3 scripts/check_coverage.py TestResults --min-line 75 --min-branch 60 \
  --min-package-line 50 --min-package-branch 35 --postgres-min-line 30 --postgres-min-branch 20 \
  --ratchet scripts/coverage-baseline.json
dotnet run --project benchmarks/Reactifact.Benchmarks -c Release -- --iterations 500
bash scripts/check_packages.sh   # NuGet pack + MapMcp consumer + CLI tool install smoke
```
