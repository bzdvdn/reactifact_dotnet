---
name: reactifact-eval
description: Evaluate Reactifact for .NET pipelines and other LLM apps over datasets with deterministic EvalRunner metrics, JSON/JSONL datasets, OnlineEvaluator over stored traces and LLMJudge metrics. Use whenever the user wants to measure, benchmark, regression-test or gate agent quality, build an eval dataset, score answers/citations/provenance, add an LLM judge, or score live traces. Not for structural test assertions/golden snapshots (reactifact-testing) or production tracing/dashboards (reactifact-observability).
---

# Evaluating pipelines with Reactifact .NET

`Reactifact` core contains deterministic eval primitives (no LLM dependency);
`Reactifact.AI` adds `LLMJudge` as an async `OnlineEvalMetric`.

## Offline dataset evaluation

```csharp
using Reactifact;

public sealed record Question(string Text);
public sealed record Answer(string Text);

var flow = new Flow("answerer");
var question = flow.Input<Question>();
flow.Output(flow.Node<Answer>("answer", EvalSteps.Reply, Inputs.Of(("question", question))));
var app = flow.BuildApplication();

var dataset = new EvalDataset<string, string>(
    "uppercase",
    [
        new EvalCase<string, string>("a", "alpha", "ALPHA"),
        new EvalCase<string, string>("b", "beta", "BETA"),
    ]);

var runner = new EvalRunner(new ScenarioLab(app));
var report = await runner.RunAsync(
    dataset,
    seed: text => new Question(text),
    actual: result => result.Context.Latest<Answer>()?.Data.Text ?? "",
    metric: (actual, expected) => Metrics.Text(actual, expected));

report.EnsurePassed(); // throws EvalFailedException on failure
Console.WriteLine(report.ToJson());
```

`EvalDataset<TInput,TExpected>`/`EvalCase` are typed and immutable;
`EvalDatasetJson.Load/Parse/ParseJsonl/Save/ToJson` load/save JSON and JSONL.
`Metrics` provides `Exact`, `Text`, `Numeric(actual, expected, tolerance)`,
`Contains`, `Json`/`JsonDiff` (structure-aware), `Citations`/`CitationScore`.
`EvalReport` exposes `Total/Passed/Failed/PassRate/MeanScore/AllPassed`,
`ToJson()` and deterministic ordering; `EvalRunner` supports sequential
deterministic runs (default) and bounded parallel runs with a completion
callback for large datasets. Extract values from `RunResult.Context` artifacts
and provenance (not just final text) for grounded checks.

## Online evaluation of live traces

```csharp
using Reactifact;

var store = new InMemoryTraceStore(); // or SqliteTraceStore / PostgresTraceStore
var evaluator = new OnlineEvaluator(store, new OnlineEvalConfig
{
    Evaluators = [OnlineMetrics.NoErrors(), MyMetric.Routed()],
    SampleRate = 1.0,
    Tag = "eval",
    FailureTag = "eval:failed",
    Annotate = true,
});

var report = await evaluator.RunOnceAsync();    // scores unscored traces
await evaluator.RunForeverAsync(TimeSpan.FromMinutes(5), cancellationToken);
```

`OnlineEvalMetric` supports sync delegates and async `ScoreAsync` via
`OnlineMetricResult`/`OnlineEvalInput` (`Inputs`/`Outputs`/`Context`/trace
metadata). `OnlineMetrics.NoErrors()` and custom metrics can inspect outputs
or rehydrate the context; pass `IAsyncEnumerable`? use the documented
`OnlineEvalInput`. In an ASP.NET Core app, `MapOnlineEval(evaluator)` exposes
`POST /api/evals/run`, `GET /api/evals/report`, `GET /api/evals/summary` (see
`Reactifact.DevOps`).

## LLM judge

```csharp
using Reactifact.AI;

var correctness = LLMJudge.Correctness(provider); // reference-based
var relevance = LLMJudge.Relevance(provider, continuous: true); // 0..1
var custom = LLMJudge.Metric(provider, "Is the answer concise?",
    key: "concise", parse: text => LLMJudge.Parse(text, continuous: true));

var metricResult = await correctness.ScoreAsync(evalInput, cancellationToken);
var parsed = LLMJudge.Parse("""{"score": true, "comment": "equivalent"}""");
```

`LLMJudge` asks for strict JSON (`{"score": ..., "comment": "..."}`), tolerates
surrounding prose, accepts booleans/numbers/continuous scores, snaps to explicit
choices and exposes `CorrectnessInstructions`/`RelevanceInstructions`/
`FaithfulnessInstructions`. Use `FakeLLMProvider` in tests for judge parsing and
wire real judges with budgets/pricing to control cost.

## Practical rules

- Keep deterministic metrics for CI gates; use LLM judges as complementary
  signals and sample online evaluation.
- Always include negative/ambiguous cases and expected `MetricResult.Detail`;
  `EnsurePassed()` makes eval a CI gate.
- Store evaluation datasets in source control; prefer JSONL for large sets.
- For retrieval quality use `RetrievalEvaluator`/`KnowledgeEval` from
  `reactifact-knowledge` (recall/precision/MRR/nDCG).
