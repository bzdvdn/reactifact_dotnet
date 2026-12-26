---
name: reactifact
description: Build, extend, review or debug .NET/C# agents and workflows with Reactifact, the typed reactive Flow runtime over versioned artifacts and provenance. Use whenever the user mentions Reactifact, Artifact, Context, Flow, typed ports, nodes, [Node] methods, recipes, Changes/Effects, provenance, wiring/contracts, deterministic replay or a C#/.NET agent graph — even if they do not name the framework. This is the entry point; load the focused skills for agents, llm, rag, knowledge, testing, eval, observability, web and migration.
---

# Reactifact for .NET — mental model and working loop

> The skill pack is the canonical .NET API surface for `0.1.0-rc.1`. Prefer it over
> guessing symbols from Python Reactifact or from other .NET agent frameworks.
> The package version is `0.1.0-rc.1`; install skills from the same CLI version.

Reactifact is a reactive runtime over **typed, versioned, provenance-aware
artifacts**. There is no imperative orchestration and no mutable state dict: the
graph of artifacts is the state. The core package has no AI or database
dependency; optional packages add `Reactifact.AI`, web, stores, knowledge, etc.

## The three invariants

1. **State changes only through returned results or effects.** A `[Node]` method
   returns a value, `Linked<T>`, `Updated<T>`, `NodeOutput<T>`/`NodeOutput.None`
   or uses injected `Changes`/`Outbox`/`Human<T>`; never mutate `Context` or an
   artifact payload. The runtime commits the changes as one atomic `Patch`.
2. **Ports declare wiring and lifecycle; node parameters are typed reads.**
   `flow.Input<T>()` declares an external input; `flow.Node<TOut>(...)` connects
   ports through `Inputs.Of(("name", port), ...)`. A port is a wake contract:
   `.Created()`, `.Updated()`, `.Changed()`, `.Deleted()`, `.Where(...)`,
   `.Debounce()`, `.Readonly()`, `.Optional()`, `.Many()`, `.Unscoped()`.
3. **Everything is a typed artifact with provenance.** Use `Linked<T>` and
   `ProvenanceLink(...)` (`Relations.DerivedFrom`, `Relations.SupportedBy`, ...)
   so answers link back to evidence and `Context.Why`/`Sources`, audit receipts
   and replay remain meaningful.

## Canonical node style (ADR 0005)

Author domain steps as typed `[Node]` methods; `Reactifact.Generators` lowers
them to a typed binder (reflection binder is a fallback and emits
`REACTIFACT001`, a warning under `TreatWarningsAsErrors`). Add the generator
package/analyzer to the project:

```xml
<PackageReference Include="Reactifact" Version="0.1.0-rc.1" />
<PackageReference Include="Reactifact.AI" Version="0.1.0-rc.1" />
<PackageReference Include="Reactifact.Generators" Version="0.1.0-rc.1"
                  OutputItemType="Analyzer" ReferenceOutputAssembly="false" />
```

Smallest end-to-end flow with a typed node and linked answer:

```csharp
using Reactifact;

var flow = new Flow("qa");
var question = flow.Input<Question>();
var answer = flow.Node<Answer>(
    "answer",
    Steps.BuildAnswer,
    Inputs.Of(("question", question)));
flow.Output(answer);

var app = flow.BuildApplication(new RunConfig { Traces = true });
var result = await app.RunAsync(new Question("why did spend jump in q2?"));
Console.WriteLine(result.Require<Answer>().Data.Text);
Console.WriteLine(result.Hash);

public sealed record Question(string Text);
public sealed record Answer(string Text);

public static class Steps
{
    [Node]
    public static Linked<Answer> BuildAnswer(Question question, Progress progress)
    {
        progress.Report("Building answer…", ProgressKind.Agent);
        return new Linked<Answer>(
            new Answer(question.Text.ToUpperInvariant()),
            id: "answer:main");
    }
}
```

`[Node]` parameters can be typed inputs (`Artifact<T>`, payload `T`,
`IReadOnlyList<Artifact<T>>`, `IReadOnlyList<T>`, `[FromInput("...")]`) and
special collaborators: `Progress`, `Changes`, `Outbox`, `Human<TOut>`,
`Access`, `IReadOnlyContext`, `RuntimeResources`, `ArtifactEvent`,
`IProgress<string>`, `CancellationToken`; services use `[FromService]`.
Return `T`, nullable `T` (`null` = no-op), `Linked<T>`, `Updated<T>`,
`NodeOutput<T>`, or `Task`/`ValueTask` variants. **Input binding keys must match
the parameter name**; missing non-null `Artifact<T>` bindings fail fast at
`Flow.Node(...)` registration.

`NodeContext<TOut>` is the low-level escape hatch for dynamic/generic helpers
and tiny inline lambdas — not the default style for domain steps. Keep step
bodies thin and call pure domain functions/services that do not accept
`NodeContext` or `RuntimeResources`.

## Start from a template

```bash
dotnet new install Reactifact.Templates
dotnet new reactifact-agent -n MyAgent && dotnet run --project MyAgent
dotnet new reactifact-web -n MyWebAgent && dotnet run --project MyWebAgent
```

For ASP.NET Core, `Reactifact.Hosting` wires the same flow into standard DI:

```csharp
builder.Services.AddReactifact(options =>
{
    options.Flow = flow;
    options.RunConfig = new RunConfig { Traces = true };
});
var app = builder.Build();
var reactifact = app.Services.GetRequiredService<Application>();
app.MapReactifactChat(reactifact, new ReactifactChatOptions
{
    SeedFactory = message => new Question(message),
    ReplyFactory = result => result.Context.Latest<Answer>()?.Data.Text ?? "No answer.",
});
app.MapReactifactDashboard(reactifact);
```

## Working loop

0. **Prefer async-first APIs** in server/host code: `*Async` methods for runs,
   chat, session/trace/key-value/checkpoint stores and `ContextSerializer`
   (`SaveFileAsync`/`LoadFileAsync`). Sync members are convenience wrappers for
   scripts/tests; never wrap an async call in `.Result`/`.Wait()` in a request
   path. Legacy sync-only stores are offloaded by async adapters with `Task.Run`.
1. **Design the artifacts and ports first** — name the typed inputs, outputs and
   evidence links before writing code.
2. **Implement steps as `[Node]` methods** with typed inputs and small bodies.
3. **Wire the `Flow`** in a `Flow/Flow.cs` file; keep `Models/`, `Steps/`,
   `Domain/`, `Web/`, `Console/` separate like the repository examples.
4. **Inspect the static contract** with `flow.Wiring()`, `flow.Describe()`,
   `flow.Mermaid()`, `flow.Validate()` and the `reactifact contracts` CLI.
5. **Test deterministically** with `ScenarioLab`/`FakeLLMProvider`/`Replay`
   (see `reactifact-testing`), then measure quality with `EvalRunner`/`OnlineEvaluator`
   (see `reactifact-eval`).
6. **Gate the change** with `dotnet build`, `dotnet test`,
   `dotnet format --verify-no-changes` and the benchmark smoke when touching core.

## Choose the primitive, not the workaround

1. Typed `[Node]` + `Flow` with `Inputs.Of(...)`.
2. Ports/events for reactive behavior; `Case<T>`, `AnyOf`, `Join`, `Scope` for
   composition; `Stage` for barriers.
3. Recipes for known patterns: `PlanExecute`, `MapReduce`, `ReflectionLoop`,
   `Swarm`, `AddToolAgent`, `AddSearchSources`, `AddMaterializeDoc`, `MemoryStore`.
4. Low-level `NodeContext`, `Effects` or lambdas only for genuinely dynamic,
   generic or imperative behavior; document why.

## Routing table

| Need | Skill |
| --- | --- |
| Flow ports, `[Node]` injections, joins, scopes, effects, HITL, outbox | `reactifact-agents` |
| Providers, `ToolLoop`, `AddToolAgent`, `[Tool]`, budgets, prompts | `reactifact-llm` |
| Sources, search/materialize, citations, RAG recipes | `reactifact-rag` |
| Ingestion, connectors, extractors, indexes, jobs, knowledge CLI | `reactifact-knowledge` |
| `ScenarioLab`, fake LLM, replay, golden snapshots, xUnit | `reactifact-testing` |
| Datasets, metrics, `OnlineEvaluator`, `LLMJudge` | `reactifact-eval` |
| Traces, `ActivitySource`/`Meter`, stores, dashboard, logging | `reactifact-observability` |
| ASP.NET Core, `AddReactifact`, chat/SSE/dashboard, security | `reactifact-web` |
| Coming from Semantic Kernel, MAF, LangChain.NET or CrewAI | `reactifact-migration` |

## Top mistakes to avoid

- Writing `flow.Node<TOut>("n", ctx => ...)` for domain steps instead of a
  typed `[Node]` method.
- Mismatching `Inputs.Of(("question", port))` with the `[Node]` parameter name.
- Calling `ctx.Resources.Require<T>()` inside every step instead of injecting
  services with `[FromService]` or constructor dependencies of tool classes.
- Mutating `Context` or payloads inside a node; return effects/results instead.
- Ignoring `REACTIFACT001` — a fallback binder is not trimming/AOT friendly.
- Building prompts with `+` concatenation; use raw multiline strings (`"""` /
  `$"""`).
- Using `Reactifact` for a trivial one-step script; `Flow` earns its keep when
  state is shared, auditable or replayed.
