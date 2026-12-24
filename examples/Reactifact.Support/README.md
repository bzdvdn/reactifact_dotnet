# Reactifact.Support

Northstar Support — a typed refund assistant ported from the Python support
example. It combines order lookup, policy retrieval, deterministic refund
decisions, optional LLM phrasing and a manager-approval HITL pause into one
`Flow`.

## Run

```bash
# deterministic CLI scenarios (no API key)
dotnet run --project examples/Reactifact.Support

# web UI on port 5080
dotnet run --project examples/Reactifact.Support -- web
# or: dotnet run --project examples/Reactifact.Support --launch-profile Web

# enable LLM phrasing when an AI provider is configured
dotnet run --project examples/Reactifact.Support -- --llm
```

## Web endpoints

The web host mounts the shared Reactifact ASP.NET Core adapter and chat engine:

- `GET /` — support chat UI
- `POST /chat`, `POST /api/chat`, `POST /api/chat/stream` (SSE)
- `GET /chat/history/{sessionId}`, `GET/DELETE /api/runs/{sessionId}`
- `GET /traces`, `GET /sessions`, `GET /hitl`, `GET /contracts`
- `GET /health`

## Layout

| File | Role |
| --- | --- |
| `Models.cs` | Typed request/order/policy/refund/reply artifacts, `ApprovalState` and `ApprovalDecision`. |
| `Services.cs` | Fake order/policy clients and data loading. |
| `SupportFlow.cs` | Flow assembly: lookup, retrieve, join, decide, approval HITL, reply, finalize. |
| `SupportChat.cs` | Chat reply/state/history adaptation. |
| `SupportServer.cs` | ASP.NET Core host and trace configuration. |
| `Program.cs` | CLI demo and web entry point. |
| `data/` | `orders.json`, `policy.json`, `policy.md` fixtures. |
| `web/index.html` | Static chat UI. |

## Audit and integrity

- **The model does not compute money.** `decide` is deterministic; the model may
  only rephrase the reply and a response that drops the order id, changes the
  amount or changes the numeric/currency tokens is ignored (the deterministic
  reply is used). The validator compares the model text against the formatter's
  literal token multiset (including length and one currency unit per amount):
  `$1,000`, `€89.00`, repeated `$89.00`, bare `89.00` and locale variants like
  `$1.000` all fail closed.
- **Idempotency is business-keyed.** `Order`, `Policy` and `Decision` use
  stable order-scoped ids; `Decision.RefundKey` is `refund:{order_id}`.
  `PolicyVersion` stays in the `Decision` content hash and approval binding,
  not in the external refund idempotency key. The same order asked about in two
  sessions—or after a policy bump—yields the same `RefundKey` instead of two
  credits.
- **Approval is bound to the decision and expires.** The manager approval
  `PendingQuestion` records the exact `Decision` content hash with its
  `decision_hash_algorithm` (`sha256`) and `decision_hash_canonicalization`
  tags, policy version, refund key and `approval_ttl_seconds` from
  `policy.json`. `SupportFlow.GetApprovalState` / `ApprovalRejection` classify
  missing `decision_id`/`decision_hash` or missing/wrong/unsupported hash
  verifier metadata as `Unverifiable` (drain/re-ask, never auto-approve);
  changed decisions as `Stale`; expired requests as `Expired`; and untagged
  pre-tag questions verified with the frozen `LegacyCanonicalJsonV1` verifier as
  `Legacy` instead of mass `Stale`. `finalize` refuses stale, expired and
  unverifiable approvals instead of applying a recomputed amount, wording
  `Unverifiable` as "couldn't verify". `Reply.ApprovalState` records
  `Approved`/`Rejected`/`Stale`/`Expired`/`Legacy`/`Unverifiable`, and
  `Reply.ApprovalHashCanonicalization` records the verifier tag used (empty
  when verification did not run), so re-checks yield the same answer.
- **Rolling deploy.** New `PendingQuestion`s write the hash tags together with
  the decision binding; enable the legacy read path only after old workers are
  drained or every writer emits tags. In a mixed fleet an old worker can write
  an untagged hash while new code is reading: `Unverifiable`/`Legacy` rows
  should be drained or re-asked rather than silently applied.
- **Audit receipts.** Build a portable receipt with `Audit.BuildReport(context,
  reply)` (JSON or Markdown); set `REACTIFACT_CODE_VERSION` and optionally
  `REACTIFACT_CODE_VERSION_DIRTY` to deployment metadata and pass `metadata`
  such as `policy_version`.

## Configuration

Copy `.env.example` to `.env` and set a provider key for optional LLM prose.
`appsettings.example.json` shows the `Reactifact:AI` and logging sections; the
shipped `appsettings.json` enables human console logging.
