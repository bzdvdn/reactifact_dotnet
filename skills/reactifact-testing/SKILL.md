---
name: reactifact-testing
description: Test Reactifact for .NET flows deterministically with ScenarioLab — seed artifacts, stub/fault resources, typed assertions, provenance/outcome/run assertions, golden snapshots, FakeLLMProvider/Replayed LLM, TraceScenario, xUnit patterns and generator/reflection binder checks. Use when writing, fixing or reviewing tests for a Reactifact flow, when a test is flaky near an LLM/tool, when checking produced artifacts or routes, or when turning a trace into a regression scenario. Not for output-quality evaluation (reactifact-eval) or production tracing (reactifact-observability).
---

# Testing Reactifact .NET flows

Tests assert on the **artifact graph a run produced**, not on internal state or
a model's prose. The runtime is deterministic; inject fakes for clocks, LLMs and
tools so tests stay offline.

## ScenarioLab

`ScenarioLab(application)` builds isolated scenarios over a fresh `Context` per
run (it forces traces on and applies overrides without mutating the base app).

```csharp
using Reactifact;

public sealed record Question(string Text);
public sealed record Answer(string Text);

public static class Steps
{
    [Node]
    public static Answer Reply(Question question) => new(question.Text.ToUpperInvariant());
}

[Fact]
public async Task Scenario_Checks_Artifacts_Relations_And_Outcome()
{
    var flow = new Flow("qa");
    var question = flow.Input<Question>();
    var answer = flow.Node<Answer>("answer", Steps.Reply, Inputs.Of(("question", question)));
    flow.Output(answer);
    var app = flow.BuildApplication(new RunConfig { Traces = true });

    var result = await new ScenarioLab(app).Scenario("uppercases")
        .Seed(new Question("hello"))
        .Expect<Answer>(a => a.Data.Text == "HELLO")
        .ExpectRuns(1)
        .ExpectOutcome(RunOutcome.Completed)
        .RunAsync();

    Assert.True(result.Outcome == RunOutcome.Completed);
}
```

Available scenario operations: `Seed<T>(data, id?)`, `Stub<T>(instance)`,
`Fault<T>(exception)` (interface proxies via `DispatchProxy`), `WithDispatcher`,
`WithBudget`, `Expect<T>(predicate?, because?)`, `ExpectAbsent<T>`,
`ExpectOutcome`, `ExpectRuns`, `ExpectErrors`, `ExpectRelation<TSource,TTarget>`,
`ExpectException<TException>`, `ExpectGolden(path, createIfMissing)`. Failures
aggregate in `ScenarioAssertionException`.

## Golden snapshots and replay

- `ScenarioResult.GoldenJson` is deterministic (sorted artifacts; no timestamps/
  durations). Create/update a golden with `REACTIFACT_UPDATE_GOLDENS=1`; commit
  the JSON file.
- `Replay.VerifyAsync(application, seedContext)` records the seed snapshot,
  runs twice and checks hash/outcome equality; use it for deterministic flows.
- `TraceScenario.FromTrace(trace, seed?)`, `.Save/.Load/.VerifyAsync` turn a
  stored `RunTrace` into a regression scenario (drift checks on outcome/agents/
  tools); `ScenarioLab.FromTrace` binds it to a lab.

## Fakes, clocks and LLM tests

- `FakeLLMProvider` (in `Reactifact.AI`): `Enqueue(LLMResponse.Text("..."))` or
  `LLMResponse.WithToolCalls([new LLMToolCall("c1", "tool", "{}")], model: "fake")`;
  register it as `RuntimeResources`/DI `ILLMProvider`. Deterministic scripts
  cover fallback, tool-loop and approval paths with no network.
- `FakeLLMProvider.StreamAsync` also emits reasoning/text events for streaming
  tests; `ReplayChatClient` records/replays JSONL `IChatClient` transcripts.
- Stub services with `ScenarioLab.Stub<T>(instance)` or `RuntimeResources`;
  inject `TimeProvider` into `Context` (`new Context(timeProvider)`) for exact
  `CreatedAt`/TTL tests.
- For `[Node]` methods prefer top-level/internal accessible types: the source
  generator lowers them and avoids `REACTIFACT001`. Tests deliberately covering
  the reflection fallback can suppress the warning or use a private nested type.

## xUnit and CI pattern

```bash
dotnet test tests/Reactifact.Tests/Reactifact.Tests.csproj -c Release
dotnet test ... --filter Category=Stress
dotnet format Reactifact.slnx --verify-no-changes --no-restore
python3 scripts/check_coverage.py TestResults --min-line 75 --min-branch 60
dotnet run --project benchmarks/Reactifact.Benchmarks -c Release -- --iterations 200 --check
```

Keep assertions specific: check the produced artifact data, relation names and
provenance ids, node counts, trace spans and outcome. For a new example, add a
test that builds the flow, runs with deterministic fixtures/FakeLLMProvider and
verifies the final artifact and key provenance edge.
