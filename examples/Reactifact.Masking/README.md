# Reactifact.Masking

Send an employee directory through `MaskingLLM`: names, emails and phone
numbers leave as deterministic placeholders (`[[PERSON:EMP-010]]`,
`[[EMAIL:...]]`, `[[PHONE:...]]`), the model analyzes the masked table, and
the original values are restored before the answer is stored or printed.

## Run

```bash
dotnet run --project examples/Reactifact.Masking          # free text
dotnet run --project examples/Reactifact.Masking -- --json # typed report via StructuredLLM
dotnet run --project examples/Reactifact.Masking -- --live # live provider (needs env key)
```

Default mode uses a deterministic offline stand-in provider; `--live` builds a
provider from environment variables (`LLMSpec.DetectEnvironment` + `.env`).
The demo checks that no original identity/contact value crossed the wire and
that the restored answer/report contains the expected top earner.

## Layout

| File | Role |
| --- | --- |
| `MaskingExample.cs` | Detectors (`RegexDetector`, `DictionaryDetector`), policy/codec, `MaskingLLM`, offline stand-in and checks. |
| `Program.cs` | Entry point. |
| `.env.example` | Optional live provider configuration. |

## See also

- [Security and reliability](../../docs/en/security-and-reliability.md)
- [Agents and AI](../../docs/en/agents-and-ai.md)
