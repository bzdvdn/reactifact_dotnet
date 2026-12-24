# Reactifact.FlowQuickstart

Clean node-first `Flow` API: `Ticket → check_policy → decide → draft_reply`,
typed callables, `Linked<T>`/`NodeOutput` provenance and one
`BuildApplication().RunAsync(...)` run.

```bash
dotnet run --project examples/Reactifact.FlowQuickstart
```

Output: `approve: I need a refund for order 42` and the `supported_by` artifact id.
