# Reactifact.ApprovalGate

Approval gate in one chat session: a node asks a free-text approval question,
`ApprovalInterpreter` classifies the human reply (`Approval`), an ambiguous
answer keeps waiting, and `deploy_on_approval` runs only when `Approval.Allows`.

```bash
dotnet run --project examples/Reactifact.ApprovalGate
```

Expected: `waiting: True · Deploy 'checkout' to production?`, still waiting on
"maybe later", then `answer: deployed 'checkout'` on "yes, ship it".
