# Getting started

## Requirements

- [.NET SDK 10.0](https://dotnet.microsoft.com/download) — the repository pins
  `10.0.116` with `rollForward: latestFeature` in `global.json`.
- Optional: PostgreSQL 14+ for `Reactifact.Postgres` (pgvector extension for
  `PgVectorIndex`), and provider API keys if you want live LLM calls.

## Build and test

```bash
dotnet build Reactifact.slnx
dotnet format Reactifact.slnx --verify-no-changes --no-restore
dotnet test tests/Reactifact.Tests/Reactifact.Tests.csproj
```

The repository is a single solution with projects under `src/`, runnable
examples under `examples/` and tests under `tests/`.

## Your first flow

```csharp
using Reactifact;

public sealed record Question(string Text);
public sealed record Answer(string Text);

var flow = new Flow("qa");
var question = flow.Input<Question>();
var answer = flow.Node<Answer>(
    "answer",
    ctx => new Answer(ctx.Value<Question>(question).Text.ToUpperInvariant()),
    Inputs.Of(("question", question)));
flow.Output(answer);

var app = flow.BuildApplication(new RunConfig { Traces = true });
var result = await app.RunAsync(new Question("hello"));

Console.WriteLine(result.Require<Answer>().Data.Text); // HELLO
Console.WriteLine(result.Outcome);                      // Completed
Console.WriteLine(result.Hash);                         // sha256 of the context
```

`Flow.BuildApplication()` compiles the static graph and returns an
`Application`. `Application.RunAsync` accepts a seed, a `Context` or a
`Budget`, and can be configured with resources, trace storage, services,
outbox dispatch and a per-run `ResourcesFactory`.

## Canonical nodes

`flow.Node<TOut>` supports typed lambdas, method groups and `[Node]`-decorated
methods. Method parameters are injected by the reflection binder or the
`Reactifact.Generators` source generator:

```csharp
public sealed record Report(string Text);
public sealed record AuditEntry(string SourceId);

[Node]
public static Linked<Report> Build(
    Artifact<Question> question,
    Changes changes,
    Progress progress,
    IReadOnlyContext context)
{
    progress.Report("Preparing report…");
    changes.Create(new AuditEntry(question.Id), $"audit:{question.Id}");
    return new Linked<Report>(new Report(question.Data.Text), $"report:{question.Id}");
}
```

Supported injections include typed and raw inputs, `NodeContext`,
`NodeContext<TOut>`, `IReadOnlyContext`, `ArtifactEvent`, `RuntimeResources`,
`Progress`, `IProgress<string>`, `Changes`, `Human<TOut>`, `Outbox`,
`CancellationToken`, services from `RuntimeResources` and `[FromInput]` /
`[FromService]` parameters. Return `T`, `T?` (`null` means no-op),
`NodeOutput<T>`, `Linked<T>`, `Updated<T>`, `Task`/`ValueTask` variants, or
`NodeOutput` from interactive helpers.

## Configuration

- **AI providers:** `LLMSpec.FromEnvironment()`, `LLMSpec.DetectEnvironment()`,
  `LLMSpec.FromMapping`, `EmbeddingSpec`, and `DotEnv.Load()`.
- **Web hosts:** read `Reactifact:AI` and `Reactifact:Logging` from
  `appsettings.json`, plus `REACTIFACT_LOG_*` environment variables.
- **Example projects:** each example ships `appsettings.json`; optional secrets
  are documented in `.env.example`. Copy it to `.env` (ignored by git).

Example `.env`:

```dotenv
OPENROUTER_API_KEY=...
OPENROUTER_MODEL=deepseek/deepseek-v4-flash
```

## Run the examples

```bash
# deterministic core demo
dotnet run --project examples/Reactifact.Demo

# support web chat on :5080
dotnet run --project examples/Reactifact.Support -- web

# DevOps agent web chat on :5081
dotnet run --project examples/Reactifact.DevOps -- web

# knowledge assistant web UI on :5082
dotnet run --project examples/Reactifact.Knowledge -- web

# multi-format knowledge ingestion + job ledger
dotnet run --project examples/Reactifact.KnowledgeFormats

# two scoped apps (research + ops) sharing one trace store on :5083
dotnet run --project examples/Reactifact.Workspaces -- web

# diff review, branch/merge research and outbox/masking walkthroughs
dotnet run --project examples/Reactifact.CodeReview -- --demo
dotnet run --project examples/Reactifact.ForkLab
dotnet run --project examples/Reactifact.Outbox
dotnet run --project examples/Reactifact.Masking

# recipes and remaining examples: crew, tour, hypothesis lab and repair planner
dotnet run --project examples/Reactifact.Crew
dotnet run --project examples/Reactifact.Tour
dotnet run --project examples/Reactifact.MedicLab
dotnet run --project examples/Reactifact.Repair
```

See [Examples](examples.md) for endpoints, modes and configuration.

## CLI

The `Reactifact.Cli` project is packable as a .NET tool named `reactifact`.
From the repository you can run it with `dotnet run`:

```bash
dotnet run --project src/Reactifact.Cli -- version
dotnet run --project src/Reactifact.Cli -- run \
  --assembly examples/Reactifact.Demo/bin/Debug/net10.0/Reactifact.Demo.dll \
  --type Reactifact.Demo.DemoPipeline --member BuildApp --seed '{"Text":"..."}'
```

See [CLI reference](cli.md) for all commands.

## Next steps

- [Core concepts](core-concepts.md)
- [Agents and AI](agents-and-ai.md)
- [Knowledge and RAG](knowledge.md)
- [Web and ASP.NET Core](web-and-aspnet.md)
