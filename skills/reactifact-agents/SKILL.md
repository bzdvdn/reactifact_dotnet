---
name: reactifact-agents
description: Author Reactifact .NET agents and steps deeply — typed Flow ports and nodes, lifecycle filters, Where/Debounce/Readonly/Optional/Many, union Case, AnyOf, Join and Scope, stages, [Node] parameter injection, Changes/Effects, Linked/Updated, Human HITL, Outbox, provenance, priorities and recipes. Use when wiring or reviewing Flow graphs, when a node runs too often/rarely or duplicates artifacts, when inputs fail to bind, or when implementing HITL/outbox side effects. Not for model calls/prompts (reactifact-llm) or retrieval (reactifact-rag).
---

# Authoring agents with typed Flow ports (.NET)

`Flow` is the single authoring object. A graph is explicit typed ports and
nodes; nodes react to artifact lifecycle events and run in deterministic
generations.

## Building a Flow

```csharp
using Reactifact;

public sealed record Question(string Text);
public sealed record Evidence(string Text);
public sealed record Answer(string Text);

var flow = new Flow("qa");

// Input port; node parameter name must match the binding key "question".
var question = flow.Input<Question>();
var evidence = flow.Node<Evidence>(
    "evidence",
    Steps.Gather,
    Inputs.Of(("question", question)));

var answer = flow.Node<Answer>(
    "answer",
    Steps.Answer,
    Inputs.Of(("evidence", evidence.Created), ("question", question.Readonly())));
flow.Output(answer);
```

Port helpers: `.Created()`, `.Updated()`, `.Changed()`, `.Deleted()`,
`.Readonly()`, `.Where(predicate)`, `.Debounce()`, `.Optional()`, `.Many()`,
`.Unscoped()`, `.Subclasses()`. `flow.Watch<T>(name?)` observes artifacts outside
the declared inputs. `flow.AnyOf(...)` wakes on any alternative (`AnyOf<T>` for
one payload type). `flow.Join(a, b, keySelectorA, keySelectorB, ...)` wakes once
all correlated ports have an artifact with the same key (2–3 members; duplicate
same-type members fail validation; ambiguous same-type candidates throw
`AmbiguousJoinError` unless `onDuplicate: JoinDuplicatePolicy.LatestBy(...)` /
`FromSelector(...)`). `Scope.ByField("QueryId").WithOwner<T>()` filters candidate
artifacts by a trigger payload field; `flow.Stage(name, reopen, wake)` creates a
quiescence barrier (staged and flat nodes cannot be mixed). `flow.Output(port)`
marks terminal ports; `flow.Wiring()`, `Describe()`, `Mermaid()`, `Validate()`
expose the static contract.

## Canonical `[Node]` steps

```csharp
public static class Steps
{
    [Node]
    public static Linked<Evidence> Gather(Artifact<Question> question, Changes changes)
    {
        changes.Create(new AuditEntry(question.Id), $"audit:{question.Id}");
        return new Linked<Evidence>(
            new Evidence(question.Data.Text),
            id: $"evidence:{question.Id}",
            new ProvenanceLink(Relations.DerivedFrom, question));
    }

    [Node]
    public static Answer Answer(Evidence evidence, Question question, Progress progress)
    {
        progress.Report("Composing answer…", ProgressKind.Agent);
        return new Answer($"{question.Text}: {evidence.Text}");
    }
}
```

Injection matrix:

| Parameter | Behavior |
| --- | --- |
| `T`, `Artifact<T>`, `IReadOnlyList<T>`, `IReadOnlyList<Artifact<T>>` | input by parameter name; `[FromInput("key")]` overrides the name; non-null artifact bindings fail fast at `Flow.Node` if missing |
| `[FromService] T` | service from `RuntimeResources`/host DI; unannotated class parameters fall back to services when no input key exists |
| `Progress`, `IProgress<string>` | ephemeral status (`progress.Report(msg, kind, data)`); `IProgress<string>` maps to `ProgressKind.Status` |
| `Changes` | high-level effects: `Create`, `CreateOnce`, `Update`, `Delete`, `Link`, `Unlink`; side artifacts may differ from the node output type |
| `Outbox` | `outbox.Enqueue(payload, idempotencyKey, kind: ..., id: ...)` creates an idempotent `PendingAction` |
| `Human<TOut>` | `human.Ask<TAnswer>(question, kind, notes, id)` returns `NodeOutput<TOut>.None` and pauses with `PendingQuestion` |
| `IReadOnlyContext`, `RuntimeResources`, `ArtifactEvent`, `CancellationToken` | read-only snapshot, typed registry, trigger event, cancellation |
| `NodeContext`/`NodeContext<TOut>` | low-level escape hatch (dynamic/generic/imperative helpers); avoid for domain steps |

Return `T`, nullable `T?` (`null` = no-op), `Linked<T>` (explicit id + links),
`Updated<T>` (optimistic update), `NodeOutput<T>` / `NodeOutput<T>.None`,
`NodeOutput.Create(data, id, links)`, `NodeOutput.Updated(id, data,
expectedVersion)`, or `Task`/`ValueTask` variants. `SourceGenerator` emits the
fast binder; unsupported signatures fall back to reflection and emit
`REACTIFACT001` (fix or suppress deliberately).

## HITL and outbox

```csharp
[Node]
public static NodeOutput<Deployment> Ask(Artifact<Request> request, Human<Deployment> human) =>
    human.Ask<Approval>(
        $"Deploy '{request.Data.Text}' to production?",
        QuestionKind.Approval,
        notes: new Dictionary<string, object?> { ["request_id"] = request.Id },
        id: $"approval:{request.Id}");

[Node]
public static Linked<Receipt> Notify(Artifact<Order> order, Outbox outbox)
{
    outbox.Enqueue(new Notification(order.Data.Id), $"notify:{order.Data.Id}",
        kind: "notify", id: $"action:notify:{order.Data.Id}");
    return new Linked<Receipt>(new Receipt(order.Data.Id), $"receipt:{order.Data.Id}");
}
```

Resolve a question with `context.ResolveQuestion(questionId, typedAnswer)`; the
next run bridges the answer artifact (`answer:{questionId}`) and wakes dependent
nodes. `RunConfig.Dispatcher` drains outbox actions after commit; use
`OutboxRetryPolicy` for backoff, `ctx.RetryAction(id)` after exhaustion, and
`Application.FlushPendingActionsAsync(context)` for startup/manual drain without
running nodes (delivery is at-least-once; make dispatchers idempotent per key).
Approval examples should bind the decision to a content hash and TTL in
`PendingQuestion.Notes` (see `Reactifact.Support`).

## Provenance, ids and determinism

Use stable business ids (`Linked<T>` id, `Changes.Create(..., id)`); auto-ids
are deterministic content hashes when no id is given. Prefer
`ProvenanceLink(Relations.DerivedFrom/SupportedBy/ExtractedFrom/MaterializedFrom,
artifact)` and read relations with `context.Related/Incoming/Why/Sources`.
Generations run against one snapshot; commits apply sequentially in stable
priority/work order even with `MaxConcurrency > 1`. `Context` is single-writer:
use `Clone()`/`Branch()` for parallel exploration and `Merge(..., resolvers)` for
conflicts. `Stage` doesn't replace budgets; set `Budget { MaxRuns, MaxIterations,
MaxDuration, MaxTokens, MaxCost }`.

## Recipes and low-level API

Reusable builders: `PlanExecute`, `MapReduce`, `ReflectionLoop`, `Swarm`,
`AddToolAgent`, `AddSearchSources`, `AddMaterializeDoc`, `MemoryStore`,
`SkillLibrary`, `SandboxTool`. Use `NodeContext<TOut>`/`Effects` only when a
single dynamic/imperative node genuinely cannot be expressed with typed inputs
and returns — for example a generic factory or a demo of runtime APIs.
