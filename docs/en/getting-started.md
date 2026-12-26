# Getting started

## Requirements

- [.NET SDK 10.0](https://dotnet.microsoft.com/download) — the repository pins
  `10.0.116` with `rollForward: latestFeature` in `global.json`.
- Optional: PostgreSQL 14+ for `Reactifact.Postgres` (and
  `Reactifact.Knowledge.Postgres` with the `pgvector` extension for
  `PgVectorIndex`), and provider API keys if you want live LLM calls.

## Build and test

```bash
dotnet build Reactifact.slnx
dotnet format Reactifact.slnx --verify-no-changes --no-restore
dotnet test tests/Reactifact.Tests/Reactifact.Tests.csproj
```

The repository is a single solution with projects under `src/`, runnable
examples under `examples/` and tests under `tests/`.

## First flow

Start from a template:

```bash
dotnet new install Reactifact.Templates
dotnet new reactifact-agent -n MyAgent
dotnet run --project MyAgent
# web chat + dashboard:
dotnet new reactifact-web -n MyWebAgent
dotnet run --project MyWebAgent
```

Or write the canonical typed `[Node]` flow directly (add `Reactifact` and
`Reactifact.Generators` packages):

```csharp
using Reactifact;

var flow = new Flow("qa");
var question = flow.Input<Question>();
var answer = flow.Node<Answer>("answer", Steps.BuildAnswer, Inputs.Of(("question", question)));
flow.Output(answer);

var app = flow.BuildApplication(new RunConfig { Traces = true });
var result = await app.RunAsync(new Question("hello"));

Console.WriteLine(result.Require<Answer>().Data.Text); // HELLO
Console.WriteLine(result.Outcome);                      // Completed
Console.WriteLine(result.Hash);                         // sha256 of the context

public sealed record Question(string Text);
public sealed record Answer(string Text);

public static class Steps
{
    [Node]
    public static Linked<Answer> BuildAnswer(Question question) =>
        new(new Answer(question.Text.ToUpperInvariant()), id: "answer:main");
}
```

`Flow.BuildApplication()` compiles the static graph and returns an
`Application`. `Application.RunAsync` accepts a seed, a `Context` or a
`Budget`, and can be configured with resources, trace storage, services,
outbox dispatch and a per-run `ResourcesFactory`. The API is async-first:
prefer `*Async` methods for runs, chat, session/trace/key-value/checkpoint
stores and `ContextSerializer.SaveFileAsync`/`LoadFileAsync`; synchronous
members (`Application.Run`, `Scenario.Run`, `Chat.Invoke`, sync store methods)
are convenience wrappers for scripts and tests. Legacy sync-only custom stores
are offloaded with `Task.Run` by async adapters instead of blocking request
threads.

In an ASP.NET Core host, `Reactifact.Hosting` wires the same application into
standard `IServiceCollection`/`IConfiguration`:

```csharp
builder.Services.AddReactifact(options =>
{
    options.Flow = flow;
    options.RunConfig = new RunConfig { Traces = true };
});
// [FromService] parameters in [Node] methods resolve from the host IServiceProvider.
// Optional hosted outbox relay: builder.Services.AddReactifactOutboxWorker(store);
var reactifact = app.Services.GetRequiredService<Application>();
app.MapReactifactChat(reactifact, new ReactifactChatOptions { /* seed/reply hooks */ });
```

## Canonical nodes

The canonical authoring style is a typed `[Node]` method lowered by
`Reactifact.Generators` (the reflection binder is the fallback). Parameters are
injected from typed inputs and special collaborators; `NodeContext<TOut>`
remains the low-level escape hatch for dynamic/generic nodes and inline
lambdas:

```csharp
public sealed record Report(string Text);
public sealed record AuditEntry(string SourceId);

public static class Steps
{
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
}
```

Supported injections include typed and raw inputs, `NodeContext`,
`NodeContext<TOut>`, `IReadOnlyContext`, `ArtifactEvent`, `RuntimeResources`,
`Progress`, `IProgress<string>`, `Changes`, `Human<TOut>`, `Outbox`,
`CancellationToken`, services from the host/`RuntimeResources` and
`[FromInput]` / `[FromService]` parameters. Return `T`, `T?` (`null` means
no-op), `NodeOutput<T>`, `Linked<T>`, `Updated<T>`, `Task`/`ValueTask`
variants, or `NodeOutput` from interactive helpers.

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
