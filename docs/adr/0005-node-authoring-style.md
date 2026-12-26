# ADR 0005: Typed `[Node]` methods as the canonical authoring style

- **Status:** accepted
- **Date:** 2026-12-26
- **Context:** The Python upstream wires nodes from type annotations
  (`def step(query: Artifact[Question], progress: Progress, changes: Changes)`
  plus `flow.node(fn, inputs=...)`) and injects typed collaborators from the
  signature. The .NET port supports two authoring paths: low-level
  `NodeContext<TOut>` delegates/lambdas and typed `[Node]` methods lowered by
  `Reactifact.Generators` (with a reflection binder fallback). Examples drifted:
  DevOps and Knowledge used typed `[Node]` steps, while Support used
  `NodeContext` with string input keys and passed `NodeContext` into a pure
  reply composer.

## Decision

1. **Canonical application authoring uses typed `[Node]` methods.** A step is a
   static method marked `[Node]` whose parameters are explicit typed flow inputs
   (`Artifact<T>`, payload `T`, `IReadOnlyList<Artifact<T>>`/`IReadOnlyList<T>`,
   `[FromInput("...")]`) and special collaborator injections (`Progress`,
   `Changes`, `Outbox`, `Human<TOut>`, `Access`, `IReadOnlyContext`,
   `RuntimeResources`, `ArtifactEvent`, `IProgress<string>`, `CancellationToken`).
   Services are injected with `[FromService]`. Returns are domain values
   (`T`, nullable `T`, `Linked<T>`, `Updated<T>`, `NodeOutput<T>`) in
   sync/`Task`/`ValueTask` form.
2. **The source generator is the default binding path.** Its typed delegate
   emission avoids per-run reflection; reflection `NodeMethodBinder` remains a
   compatibility fallback for unsupported signatures and emits the
   `REACTIFACT001` warning (treated as an error under `TreatWarningsAsErrors`,
   so AOT-sensitive projects must fix or explicitly suppress it).
3. **`NodeContext<TOut>` is a low-level escape hatch, not the default style.**
   It stays supported for dynamic/imperative nodes that combine several
   runtime-coupled effects in one body, generated recipes and adapters, and
   small inline lambdas in tests/quickstarts. It must not be used to avoid
   declaring typed inputs or to hide domain dependencies. Missing artifact
   input bindings fail at `Flow.Node` registration with an actionable error
   instead of surfacing as a runtime service lookup failure.
4. **Steps stay thin and domain logic stays pure.** A `[Node]` method binds
   inputs/collaborators and delegates to a domain function or service that does
   not accept `NodeContext`/`RuntimeResources`; e.g. LLM composition takes
   `ILLMProvider?` and `CancellationToken`, not `NodeContext`.
5. **Examples and docs teach the canonical style.** All flow examples
   (`Reactifact.Support`, `Reactifact.DevOps`, `Reactifact.Knowledge`,
   `ApprovalGate`, `ChatExample`, `CodeReview`, `Crew`, `Demo`,
   `FinTechAudit`, `FlowQuickstart`, `ForkLab`, `MedicLab`, `Outbox`,
   `Repair`, `RepoAgent`, `SandboxExample`, `StarterApp`, `Tour`,
   `Workspaces`) use typed `[Node]` steps and reference
   `Reactifact.Generators`. Dynamic generic helpers (for example the swarm
   `AgentFlow<TInput,TOutput>` builder in `Tour`) remain `NodeContext`
   lambdas as an explicit escape hatch. `docs/en|ru/core-concepts.md` map
   Python annotation injection to C# signatures and special parameter types;
   `NodeContext` is described as the advanced/escape-hatch API. No public API
   is removed or obsoleted before 1.0.

## Consequences

- **Positive:** compile-time contracts between `Flow` bindings and step
  signatures; generated code has no reflection on the hot path; steps are
  plain methods that can be unit-tested with ordinary arguments; AOT/trimming
  story improves because the generator emits direct calls.
- **Trade-off:** the injection surface is an explicit matrix of types/attributes
  instead of Python's runtime type-hint reflection, and unsupported signatures
  still fall back to reflection. New special parameters require updates to
  both the generator analyzer and `NodeMethodBinder`, so parity tests between
  the generated and reflection binders are required.
