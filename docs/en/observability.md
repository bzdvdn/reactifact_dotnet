# Observability and evaluation

## Run traces

Enable tracing on `RunConfig` (`Traces = true`, optional `TraceStore`) or with
`Application.WithTraces()` / `WithTraceStore(store)`.

A `RunTrace` records:

- `Id`, `Flow`, `Outcome`, `StartedAt`, `DurationMs`, `Runs`, `Iterations`,
  `Errors`, final `Hash`;
- `Generations` and `NodeSpan`s: node/agent name, stage, trigger, contract,
  reads, writes/write refs, provenance relations, committed/succeeded/isolated
  status and error, duration;
- `ToolCallSpan`s and `LlmCallSpan`s (messages, response, reasoning, tool calls,
  token usage) when providers/tools are traced;
- `SessionId`, `Scope`, `Branch`, `ParentRunId` (from `ResourceContext`),
  pending question ids/resumed ids, `Metadata` and `TraceTruncated`.

`RunConfig.Resources.Redactor` (`IRedactor`, `RegexRedactor`, `NoopRedactor`)
redacts trace text (artifact preview data, LLM messages/responses/reasoning,
tool args/output/errors) without altering live context data.

`ActivitySource` spans are emitted through `ReactifactTelemetry` for
`reactifact.run` and node/LLM/tool activity; wire your OpenTelemetry exporter
to consume them.

## Trace dashboard and APIs

The ASP.NET Core adapter serves Python-parity HTML views and JSON APIs:

- `GET /traces`, `GET /traces/{id}` — trace list/detail with timeline, spans,
  LLM/tool calls, artifacts, provenance and annotations.
- `GET /sessions`, `GET /sessions/{id}`, `GET /hitl` — session and pending
  question views.
- `GET /contracts`, `GET /contracts/describe`, `/contracts/mermaid`,
  `/contracts.md`, `/api/contracts` — static wiring contracts.
- JSON APIs under `/api/ui/*`: filters (agent, type, outcome, errors, session,
  tag, branch, parent, scope, date), tags/annotations, comparison, export,
  diagram, trace columns (`/api/ui/columns`).
- Trace columns (`ReactifactApiOptions.TraceColumns`, `TraceColumns.Chat()`)
  project session/run field values (for example `Question`, `Answer`,
  `Sources`) into list views. JSON arrays are rendered as JSON text (matching
  Python), and contract chips merge short and fully qualified type names.

## Structured logging (`Reactifact.Logging`)

Core logging uses `Microsoft.Extensions.Logging.Abstractions`; the library is
silent by default. `Reactifact.Logging` configures correlated console/file
loggers:

```csharp
using Reactifact.Logging;

using var logging = ReactifactLogging.Configure(); // console human format
using var jsonLogs = ReactifactLogging.Configure(options =>
{
    options.Format = "json";
    options.Level = Microsoft.Extensions.Logging.LogLevel.Debug;
    options.File = new LogFileOptions { Path = "logs/reactifact.log", Rolling = "day", RetainDays = 7 };
});
```

ASP.NET Core:

```csharp
builder.Logging.ClearProviders();
builder.Logging.AddReactifactLogging(builder.Configuration);
```

`appsettings.json` section `Reactifact:Logging`:

```json
{
  "Reactifact": {
    "Logging": {
      "Level": "Information",
      "Format": "human",
      "Console": true,
      "Categories": { "Reactifact.AI.ToolLoop": "Debug" },
      "File": { "Path": "logs/reactifact.log", "Rolling": "day", "RetainDays": 7 }
    }
  }
}
```

Environment overrides: `REACTIFACT_LOG_LEVEL` (fallback `LOG_LEVEL`),
`REACTIFACT_LOG_FORMAT=human|json` (fallback `LOG_FORMAT`),
`REACTIFACT_LOG_CONSOLE=0|1`, `REACTIFACT_LOG_FILE`,
`REACTIFACT_LOG_FILE_ROLLING=day|none`, `REACTIFACT_LOG_RETAIN_DAYS`.

`LogContext` (AsyncLocal) adds correlation fields (`run_id`, `session_id`,
`generation`, `agent`, `request_id`); `LogContext.Bind("tenant", "acme")` adds
domain fields. Logs carry metadata (statuses, durations, counters, artifact/tool
ids) and never prompts, artifact payloads or tool arguments.
`RuntimeResources.LoggerFactory`/DI `ILoggerFactory` take precedence over the
global factory.

## ScenarioLab

`ScenarioLab` runs deterministic regression scenarios:

```csharp
var lab = new ScenarioLab(() => flow.BuildApplication());
var scenario = lab.Scenario("happy-path")
    .Stub<IClock>(...)
    .Fault<IPayments>(new PaymentException("boom"))
    .Expect<Answer>(answer => answer.Text.Contains("3580"))
    .ExpectRelation<Answer, Question>(Relations.SupportedBy)
    .ExpectGolden("golden/happy-path.json");
var result = await scenario.RunAsync();
```

`Fault<T>` uses `DispatchProxy` (interfaces only), expectations aggregate into
`ScenarioAssertionException`, and golden snapshots are deterministic JSON.

## Audit receipts and context hashing

`Audit.BuildReport(context, answer)` turns a finished run into a portable
receipt (`AuditReport`, JSON or Markdown): the answer content hash, the
provenance chain with per-artifact hashes, relation edges, source locators and
`ContextSha256`.

`ContextHashing.ContextHash(context)` covers canonical **state**: context
version, every artifact's id/type/version and canonical content hash, plus
relations. Timestamps are excluded, so identical state hashes identically. It
is not a hash of code, model or prompt: different prose changes the answer's
content hash, while a semantically identical state produced by another model,
prompt or code version hashes the same.

Receipts therefore record those version markers alongside the hash:
`AuditReport.CodeVersion` (`REACTIFACT_CODE_VERSION` when set, otherwise the
package version), `ModelId` (explicit `model_id` resource extra, a registered
provider's `Model`, or provider type name), `PromptVersion` and `Metadata` (for
example a domain `policy_version`).

```csharp
var report = Audit.BuildReport(
    result.Context,
    result.Require<Reply>(),
    sessionId: "support-1",
    promptVersion: "support:v2",
    metadata: new Dictionary<string, string> { ["policy_version"] = policyVersion });
Console.WriteLine(Audit.ReportToMarkdown(report));
```

## Offline evaluation

- `Metrics`: `Exact`, `Text`, `Numeric`, `Contains`, `Json`/`JsonDiff`,
  `CitationScore`, `Citations`.
- `EvalCase<TInput, TExpected>`, `EvalDataset<TInput, TExpected>`,
  `EvalRunner` (runs cases as scenarios), `EvalReport` (`ToJson()`,
  `EnsurePassed()`), `EvalFailedException`.
- `EvalRunner.RunAsync(..., maxConcurrency, onResult, ct)` runs cases with
  bounded parallelism while keeping results in dataset order and invoking
  `onResult` on completion; `maxConcurrency: 1` stays sequential.
- `EvalDatasetJson` loads/saves typed datasets as JSON (`{"name","cases"}` or
  `{"name","examples"}` for Python compatibility, plus `id`/`input`/`expected`
  aliases) or JSONL (`.jsonl`/`.ndjson`, one case per line).
- Retrieval evaluation: `RetrievalCase`, `RetrievalMetrics`,
  `RetrievalEvaluator`, `RetrievalReport`, `KnowledgeEval.EvaluatePipelineAsync`.

## Online evaluation

`OnlineEvaluator` samples finished traces from an `ITraceStore`, scores them,
tags passes/failures in review-capable stores and aggregates results.

```csharp
var evaluator = new OnlineEvaluator(traceStore, new OnlineEvalConfig
{
    Evaluators =
    [
        OnlineMetrics.OutputPresent("answer"),
        OnlineMetrics.NoErrors(),
        OnlineMetrics.TrajectoryMatch("superset", steps: "agents"),
        LLMJudge.Correctness(provider), // async metric
    ],
    SampleRate = 0.5,
    Strategy = "random",
    Seed = 42,
    Limit = 100,
    Tag = "eval",
    FailureTag = "eval:failed",
    Annotate = true,
    PassedThreshold = 1.0,
});
var report = await evaluator.RunOnceAsync();
```

- `OnlineEvalConfig` filters by session/outcome/tags, selects `head` or seeded
  `random` sampling, optionally supplies `ContextProvider` (full text scoring)
  and `ReferenceProvider` (ground truth trajectory/fields).
- `OnlineEvalInput` exposes `Trace`, optional `Context`, `Inputs`, `Outputs`
  (`answer`, `sources` or `artifacts`), and `ReferenceOutputs`.
- `OnlineEvalMetric` has sync and async constructors plus
  `ScoreAsync(input, cancellationToken)`; `OnlineEvaluator` awaits it. The
  sync `Evaluate` property is kept for compatibility and throws on async
  metrics.
- `LLMJudge` builds async online metrics (`Correctness`, `Relevance`,
  `Faithfulness`, `Metric`, `ScoreAsync`) with strict-JSON prompts and tolerant
  parsing (`Parse`): booleans, continuous scores, explicit `choices`, partial
  JSON and prose fallback. Rubrics are exposed as `CorrectnessInstructions`,
  `RelevanceInstructions` and `FaithfulnessInstructions`.
- `OnlineMetrics`: `OutputPresent`, `NoErrors`, `TrajectoryMatch`
  (`strict`/`unordered`/`subset`/`superset`; steps `agents`/`events`/`reads`/
  `writes`).
- `OnlineReport` has `Overall`, `Aggregate()`, `ToDictionary()`, `ToJson()`,
  `Render()`, counts `Sampled/Evaluated/Skipped/Annotated/Failed`.
- `RunForeverAsync(interval, stopToken, maxBatches)` repeats batches and logs
  failures without stopping.
- ASP.NET Core endpoints via `app.MapOnlineEval(evaluator)`:
  `POST /api/evals/run`, `GET /api/evals/report`, `GET /api/evals/summary`.
  The DevOps example mounts these endpoints and offers `online-eval` CLI mode.

## Known limitations

- Deterministic text metrics use exact comparison after whitespace
  normalization; use `LLMJudge` metrics when semantic grading is needed.
- No built-in OTLP exporter or trace retention policy besides store-specific
  caps; connect OpenTelemetry to the `ActivitySource`.
