using System.Text.RegularExpressions;

namespace Reactifact.DevOps;

/// <summary>Rewriting guardrail that strips password/token/api-key credentials from text.</summary>
public sealed class SecretRedactionGuardrail : IGuardrail
{
    private static readonly Regex Secret = new(
        @"(?i)\b(password|passwd|token|secret|api[_-]?key)\s*[:=]\s*\S+",
        RegexOptions.CultureInvariant);

    /// <inheritdoc />
    public string Name => "secret_redaction";

    /// <inheritdoc />
    public GuardrailDecision Check(object? data, IReadOnlyContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var text = DevOpsGuardrailPayload.TextOf(data);
        if (text is null)
        {
            return new GuardrailDecision { Guardrail = Name };
        }
        var redacted = Secret.Replace(text, match => $"{match.Groups[1].Value}=[REDACTED]");
        if (string.Equals(redacted, text, StringComparison.Ordinal))
        {
            return new GuardrailDecision { Guardrail = Name };
        }
        return new GuardrailDecision
        {
            Action = GuardrailAction.Redact,
            Reason = "redacted a credential",
            Data = DevOpsGuardrailPayload.WithText(data!, redacted),
            Guardrail = Name,
        };
    }
}
