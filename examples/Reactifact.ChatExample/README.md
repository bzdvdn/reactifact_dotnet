# Reactifact.ChatExample

Minimal offline multi-turn chat with one artifact model
(`ConversationMessage`) written by both user and assistant, session
persistence through `Chat`, and `ChatMemory { Keep = 4 }` pruning the thread to
the last four messages.

```bash
dotnet run --project examples/Reactifact.ChatExample
```
