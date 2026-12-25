# ADR 0002: Transactional copy-on-write `Context` mutations

- **Status:** accepted
- **Date:** 2026-12-25
- **Context:** `Context.ApplyPatch` previously cloned every state container
  (`Dictionary` of artifacts, versions and deleted snapshots, all relations and
  the artifact order list) before validating a patch, and `ApplyPatches`
  cloned the whole context once more to make a batch atomic. Stale-dependency
  indexing was lazy and rebuilt by scanning all commits after every commit.
  Patch cost therefore grew O(total artifacts + commits) even for a one-artifact
  update, which dominates long-lived sessions and multi-node flows.

## Decision

1. **Patch overlay instead of full snapshot.** `ApplyPatch` and `ApplyPatches`
   run against a private `PatchTransaction` overlay that stores only touched
   artifacts, cloned version lists for touched ids, order add/remove operations,
   deleted-snapshot changes, staged relation links/unlinks, staged commits and
   events. Validation reads through the overlay and never mutates the owner.
   `Commit()` flushes the overlay with non-throwing assignments; if any operation
   throws, the overlay is discarded and the owner is untouched. A batch shares
   one overlay, preserving all-or-nothing semantics without `Clone()`.
2. **Artifact order becomes a linked list plus node index.** Append is O(1) and
   deletion is O(1) while preserving insertion order, instead of shifting a
   `List<string>` or copying it per patch.
3. **Stale-dependency index is maintained incrementally.** A `StaleIndex`
   (read → dependents) is updated once per appended commit instead of being
   invalidated and rebuilt from the full commit history. The transaction keeps
   its own index so later patches in the same batch see earlier staged commits.
4. **Single-writer guard for runs.** `Application.RunAsync(Context, ...)` takes
   an internal run lease on the context and rejects concurrent execution of the
   same instance with `InvalidOperationException`; `Clone()`/`Branch()` are the
   supported way to explore in parallel.
5. **Benchmark and contract tests.** `benchmarks/Reactifact.Benchmarks` measures
   `context.applyPatch(10k artifacts)` so regressions are visible in CI smoke
   runs, and `ContextTransactionTests` cover rollback after partial operations,
   relation link/unlink/relink within one patch, delete+recreate ordering,
   stale-event emission and concurrent-run rejection.

## Consequences

- **Positive:** a patch costs O(operations + touched versions/relations/events)
  independent of total artifact count; commit history scans are eliminated from
  the hot path; `ApplyPatches` no longer allocates a full context copy per
  generation. Semantics of commits, versions, events and ordering are unchanged,
  and public API snapshots stay identical.
- **Cost / limits:** `Clone()`, `Branch()`, `Merge()`, `Context.At()` and
  serialization remain intentionally O(context size). `Unlink` still scans the
  relation list once per operation; relation sets make membership checks O(1).
  Direct seed mutations stay uncommitted and are not covered by the overlay.
