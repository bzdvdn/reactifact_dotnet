# Core concepts

Reactifact models application state as a versioned, typed context and
orchestrates work with reactive flows. The core assembly (`Reactifact`) has no
dependency on AI providers or databases.

## Artifacts and Context

- `Artifact<T>` is an immutable handle: `Id`, `Data`, `Version`,
  `ContentHash`, `CreatedAt`, `ProducedBy`. Equality uses identity (id, version,
  content hash).
- `Context` is the mutable store of active artifacts plus version history,
  provenance relations, events, commits and pending HITL/outbox entries.
- `Create<T>(data, id?)` seeds a value idempotently; `Update<T>` bumps the
  version with optimistic concurrency (`ArtifactConflict`); `Delete` removes it.
- Runtime mutations go through `Patch` and `ApplyPatch`: operations apply
  atomically as one commit or not at all; no-op patches do not create commits.
- `IReadOnlyContext` exposes reads, history, relations and `Why`/`Sources` to
  nodes while forbidding writes.
- `Clone()`/`Branch()` create isolated copies; `Merge(other, policy?, resolvers?)`
  merges artifacts and provenance and can resolve same-id conflicts per payload
  type with `(mine, theirs) => resolved`.

## Hashing and determinism

`Hashing` and `ContextHashing` serialize canonical JSON (sorted object keys,
invariant culture, normalized numbers). Re-running the same flow with the same
inputs produces the same context hash. `JsonDefaults.Options` is the shared
serializer configuration. The .NET canonical profile is deterministic within
the .NET runtime; byte-for-byte parity with Python hashes is not guaranteed
because type ids and JSON profiles differ.

## Provenance

`Context.Link`/`Unlink` attach typed relations such as `derived_from`,
`supported_by`, `extracted_from`, `materialized_from` and custom names.
`RelationName` provides string-backed constants. `Related`, `Incoming`,
`Why` (BFS explanation) and `Sources` (locators relevant to an artifact) make
answers auditable. Flow nodes automatically link trigger inputs to outputs
(`DerivedFrom`) unless `provenance: null` is passed.

## Flow, ports and nodes

```csharp
var flow = new Flow("pipeline");
var input = flow.Input<Question>();
var enriched = flow.Node<Enriched>("enrich", Enrich, Inputs.Of(("question", input)));
flow.Output(enriched);
```

Ports select artifact types and lifecycle events:

| Method | Meaning |
| --- | --- |
| `Created()`, `Updated()`, `Changed()`, `Deleted()` | Lifecycle event filter |
| `Readonly()` | Read existing artifacts without waking on creation |
| `Where(predicate)` | Payload predicate |
| `Debounce()` | Collapse multiple events into one node wake |
| `Optional()` | Input may be absent |
| `Many()` | Read all matching artifacts |
| `Unscoped()` | Exclude a binding from node scope correlation |
| `Case<U>()` | Typed branch from an interface/union result |

`flow.Output(port)` marks outputs for contracts/serialization. `Describe()`,
`Mermaid()` and `Wiring()` expose static contracts; `MapReactifact` serves them
in the web UI.

### Composition

- `flow.AnyOf(portA, portB, …)` fans multiple ports into one input. Typed
  `AnyOf<T>` requires the same payload type; untyped `AnyOf` supports mixed
  types via `ctx.GetAny(name)`.
- `flow.Join(a, b, c, keyA, keyB, keyC)` correlates 2–3 trigger ports by key and
  wakes once all have matching artifacts. Each artifact type may appear once in
  a group; multiple same-type artifacts matching one key fail loud with
  `AmbiguousJoinError` before commit unless `onDuplicate:
  JoinDuplicatePolicy.LatestBy(...)`/`FromSelector(...)` is explicit.
  `Replay.VerifyState`/`RecordProvenance` guard same-Context retries, and
  `flow.Warnings()` reports `join_multiple_producers`.
- `Scope.ByField("QueryId")` (or `Scope.ByKey`) correlates inputs to a trigger;
  `WithOwner<T>()` limits correlation to artifacts owned by a type, matching
  the Python `Scope(field, Model)` semantic. Apply with `scope:` on a node or
  stage node registration.
- Use `Inputs.Of(("a", portA), ("b", portB))` to bind ports by name.

### Node authoring

**Canonical style: typed `[Node]` methods.** The C# equivalent of Python's
annotation-driven injection is an explicit method signature lowered by
`Reactifact.Generators` (reflection binder as fallback). Parameters are typed
inputs (`Artifact<T>`, payload `T`, lists, or `[FromInput("...")]`) and special
collaborators (`Progress`, `Changes`, `Outbox`, `Human<TOut>`, `Access`,
`IReadOnlyContext`, `RuntimeResources`, `ArtifactEvent`, `IProgress<string>`,
`CancellationToken`); services use `[FromService]`. Results are domain values
(`T`, nullable `T`, `Linked<T>`, `Updated<T>`, `NodeOutput<T>`) in sync,
`Task` or `ValueTask` form:

```csharp
[Node]
public static Linked<Answer> Build(Artifact<Question> question, Changes changes, Progress progress)
{
    progress.Report("Building answer…");
    changes.Create(new AuditEntry(question.Id), $"audit:{question.Id}");
    return new Linked<Answer>(new Answer(question.Data.Text), id: $"answer:{question.Id}");
}
```

Keep steps thin: call a pure domain function/service that does not accept
`NodeContext`. `NodeContext<TOut>` is the low-level escape hatch for
dynamic/imperative nodes, recipes/adapters and inline lambdas — not the default
for domain steps.

**Low-level helpers (`NodeContext<TOut>`):**

- `NodeContext<TOut>` exposes `Get/Value/GetAll/TryGet`, `Ask<TAnswer>`,
  `Outbox(...)`, `Create/Update/Delete/Link/Unlink`, `Progress`, `Changes`,
  `Resources`, `CancellationToken` and `Context`.
- `Changes` (auto-injected and also available on `NodeContext`) is the
  high-level effect facade: `Create/CreateOnce/Update/Delete/Link/Unlink`.
  Side artifacts may have a different type from the node’s declared output.
- `Linked<T>` = create with explicit id and provenance links;
  `Updated<T>` = update with explicit id and optional expected version.
- `NodeOutput<T>.None` is a typed no-op; `NodeOutput.None` is untyped.
- `ctx.Ask<TAnswer>(question, kind)` / `Human<TOut>.Ask<TAnswer>(...)` creates
  a `PendingQuestion` artifact and pauses; resolving it and re-running
  continues the flow.

### Typed expectations

Attach pre-registered expectations to a node to validate produced artifacts
before commit. `Expectation` specifies `Id`, optional `ArtifactType` (short
name, full name or stable type id), dotted `Field` path, `Op`
(`Eq`/`Ne`/`In`/`NotIn`/`Exists`/`NotExists`/`Gt`/`Ge`/`Lt`/`Le`/`Contains`/`Matches`),
`Value`, optional `Description` and `Message`. Node overloads accept
`expectations` and `onExpectationViolation` (`ExpectationAction.Block` by
default, or `ExpectationAction.Flag`):

```csharp
var answer = flow.Node<Payment>("pay", BuildPayment, Inputs.Of(("req", request)),
    expectations:
    [
        new Expectation
        {
            Id = "positive-amount",
            ArtifactType = nameof(Payment),
            Field = "amount",
            Op = ExpectationOp.Gt,
            Value = 0,
        },
    ],
    onExpectationViolation: ExpectationAction.Block);
```

`Block` throws `ExpectationViolation` before the generation commits (no patch
is applied); with `RunConfig.IsolateErrors` the node is isolated like other
node failures. `Flag` records an `ExpectationResult` artifact and an
`expectation_failed` trace decision (`RunTrace.Decisions`) and lets the run
continue. `CompiledFlow.ExpectationManifest` (`flow.ExpectationManifest()`) is
content-addressed (`ManifestSha256`) and seeded into the `Context` before the
first run; `AuditReport.ExpectationManifests` / `ExpectationResults` and the
Markdown receipt expose it. Duplicate ids or invalid op values fail flow
validation. `Expectations.BuildManifest` and `Expectations.Evaluate` are
available for direct use.


## Runtime

1. Events are matched against ports and nodes.
2. Nodes run in deterministic generations. `MaxConcurrency` permits real
   parallel node execution, while commits apply sequentially in stable
   priority/work order so hashes do not depend on completion order.
3. `Budget` limits runs, iterations, wall time, total LLM tokens and cost;
   outcomes include `Completed`, `BudgetRunsExceeded`, `BudgetTimeExceeded`,
   `IterationsExhausted`, `BudgetTokensExceeded`, `BudgetCostExceeded` and
   `QuotaExceeded`. `RunResult` exposes token totals and cost; quota is checked
   per principal through `RuntimeResources.Quota`.
4. `IsolateErrors` captures node failures as isolated errors; fail-loud cancels
   neighbours via a linked cancellation token.
5. `RunConfig` controls traces (`Traces`, `TraceStore`), progress sinks,
   `Resources`, `Services`, `ResourcesFactory`, outbox `Dispatcher`, retry
   policies and trace redaction.
6. `ResourceContext` passes `SessionId`, `Request` metadata (`branch`,
   `parent_run_id`, `scope`, `trace_metadata`) and `Tick` into resources and
   traces.

## HITL and outbox

- `PendingQuestion` stores question text, `QuestionKind`, answer type and
  resolution. `Context.ResolveQuestion(id, answer)` records the human answer;
  the next run bridges it to a typed artifact and wakes dependent nodes.
- `PendingAction` records an external side effect as state. A configured
  `IOutboxDispatcher` dispatches after commit; `OutboxRetryPolicy` retries with
  backoff and marks failures with `OnDispatchError`. `Application.FlushPendingActionsAsync`
  drains pending actions without running nodes for startup/manual recovery;
  `Reactifact.Hosting` adds an optional `AddReactifactOutboxWorker` relay;
  delivery is at-least-once and dispatchers must be idempotent per key.

## Sources

`ISource` models retrieval/resolution outside the core agent loop:

- `SourceRef` carries `SourceId`, `Locator`, `Fragment`, `Title`, `Excerpt`,
  `Score`, `QueryId` and metadata with a stable SHA-1 `StableId()`.
- `SourceSearch.SearchAsync(resources, query, ownerId, limit)` queries every
  registered source, ranks by score, scopes refs by owner/query id and returns
  stable reference ids.
- Built-ins: `FileSystemSource`, `CsvSource` (returns structured `SourceTable`),
  `WebSource` (lazy HTTP fetch/cache with HTML-to-text), and
  `Reactifact.Knowledge.IndexSource` (vector/keyword retrieval over a knowledge
  pipeline).
- Flow recipes: `flow.AddSearchSources(port)` fans out over registered sources
  and creates idempotent `SourceRef` artifacts; `flow.AddMaterializeDoc<TDoc>`
  resolves refs lazily into documents linked `materialized_from`, with optional
  `docFactory`, field mapping and failure callback.

## Scenarios, eval and testing

- `ScenarioLab` provides deterministic scenarios with `Stub<T>`, `Fault<T>`,
  expectations (`Expect`, `ExpectAbsent`, `ExpectRelation`, `ExpectOutcome`,
  `ExpectGolden`, …) and scenario assertion aggregation.
- `EvalRunner` runs `EvalDataset<TInput, TExpected>` cases through scenarios
  with `Metrics` (`Exact`, `Text`, `Numeric`, `Contains`, `Json`, `Citations`),
  produces `EvalReport` JSON and supports bounded parallel execution with
  completion callbacks. `EvalDatasetJson` loads/saves typed JSON and JSONL
  datasets.
- `OnlineEvaluator` scores live runs from an `ITraceStore` with trace-level or
  context-rehydrated evaluators, awaiting sync/async `OnlineEvalMetric`s (for
  example `LLMJudge`), tags passes/failures and aggregates reports.
  See [Observability and evaluation](observability.md).
