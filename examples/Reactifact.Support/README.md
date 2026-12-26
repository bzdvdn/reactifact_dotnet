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
- `GET /api/support/receipt/{sessionId}` — audit receipt for the session's latest reply
- `GET /health`

## Layout

The example follows the Python upstream split: models, flow assembly, steps,
services, domain rules, receipts and transports live in separate folders (all
keep the `Reactifact.Support` namespace for simple imports).

| Path | Role |
| --- | --- |
| `Models/Models.cs` | Typed request/order/policy/refund/reply artifacts, `ApprovalState` and `ApprovalDecision`. |
| `Services/Services.cs` | Fake order/policy clients and data loading. |
| `Flow/Flow.cs` | Flow assembly: lookup, retrieve, join, decide, approval HITL, reply, finalize. |
| `Steps/Steps.cs` | Typed `[Node]` step methods (`LookupOrder`, `RetrievePolicy`, `Decide`, `Reply`, `Finalize`). |
| `Steps/ReplyComposer.cs` | Deterministic reply composition and LLM prose validation (takes `ILLMProvider?`, not `NodeContext`). |
| `Domain/RefundDomain.cs`, `Domain/Approval.cs` | Pure refund rules/money formatting and decision-hash/TTL approval checks. |
| `Prompts/Prompts.cs` | Multiline raw-string prompt constants for optional LLM phrasing. |
| `Chat/Chat.cs` | Chat reply/state/history adaptation. |
| `Receipts/Receipt.cs` | Audit receipt (`Audit.BuildReport`) builder and CLI summary. |
| `Web/Server.cs` + partials | ASP.NET Core host, trace configuration and appsettings/LLM configuration. |
| `Console/Cli.cs` | CLI demo and web entry point (minimal `Program.cs`). |
| `data/` | `orders.json`, `policy.json`, `policy.md` fixtures. |
| `Web/templates/index.html` | Static chat UI. |

## Audit and integrity

- **The model does not compute money.** `decide` is deterministic; the model may
  only rephrase the reply and a response that drops the order id, changes the
  amount or changes the numeric/currency tokens is ignored (the deterministic
  reply is used). The validator compares the model text against the formatter's
  literal token multiset (including length and one currency unit per amount):
  `$1,000`, `€89.00`, repeated `$89.00`, bare `89.00` and locale variants like
  `$1.000` all fail closed.
- **Pre-registered expectations.** `decide` carries two `BLOCK` expectations:
  `refund-non-negative` (`amount >= 0`) and `refund-supported-currency`
  (`currency` in `USD`/`EUR`/`GBP`). They are checked before commit; the
  content-addressed manifest is seeded into the `Context` and surfaced by
  `SupportReceipt.Build`/`Summary`, the CLI `receipt:` lines and
  `GET /api/support/receipt/{sessionId}`.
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
  questions without hash verifier tags as `Unverifiable`. `finalize` refuses
  stale, expired and unverifiable approvals instead of applying a recomputed
  amount, wording `Unverifiable` as "couldn't verify". `Reply.ApprovalState`
  records `Approved`/`Rejected`/`Stale`/`Expired`/`Unverifiable`, and
  `Reply.ApprovalHashCanonicalization` records the verifier tag used (empty
  when verification did not run), so re-checks yield the same answer.
- **Untagged approvals.** `PendingQuestion`s write the hash algorithm and
  canonicalization tags together with the decision binding; missing or
  unsupported tags are classified as `Unverifiable` and must be drained or
  re-asked rather than silently applied.
- **Audit receipts.** Build a portable receipt with `Audit.BuildReport(context,
  reply)` (JSON or Markdown); set `REACTIFACT_CODE_VERSION` and optionally
  `REACTIFACT_CODE_VERSION_DIRTY` to deployment metadata and pass `metadata`
  such as `policy_version`.

## Configuration

Copy `.env.example` to `.env` and set a provider key for optional LLM prose.
`appsettings.example.json` shows the `Reactifact:AI` and logging sections; the
shipped `appsettings.json` enables human console logging.
