namespace Reactifact;

/// <summary>Redacts PII in string fields through any <see cref="IRedactor"/>.</summary>
public sealed class PIIGuardrail : IGuardrail
{
    private readonly IRedactor _redactor;
    private readonly IReadOnlyList<string>? _fields;

    /// <summary>Creates a PII guardrail.</summary>
    /// <param name="redactor">Redactor applied to each string field.</param>
    /// <param name="name">Guardrail name (default <c>pii</c>).</param>
    /// <param name="fields">Optional string field names to inspect; all public string fields when null.</param>
    public PIIGuardrail(IRedactor redactor, string name = "pii", IReadOnlyList<string>? fields = null)
    {
        _redactor = redactor ?? throw new ArgumentNullException(nameof(redactor));
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Name = name;
        _fields = fields;
    }

    /// <inheritdoc />
    public string Name { get; }

    /// <inheritdoc />
    public GuardrailDecision Check(object? data, IReadOnlyContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var updates = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (field, value) in GuardrailPayload.StringFields(data, _fields))
        {
            var redacted = _redactor.Redact(value);
            if (!string.Equals(redacted, value, StringComparison.Ordinal))
            {
                updates[field] = redacted;
            }
        }
        if (updates.Count == 0)
        {
            return new GuardrailDecision { Guardrail = Name };
        }
        return new GuardrailDecision
        {
            Action = GuardrailAction.Redact,
            Reason = "redacted " + string.Join(", ", updates.Keys.OrderBy(key => key, StringComparer.Ordinal)),
            Data = GuardrailPayload.ReplaceFields(data, updates),
            Guardrail = Name,
        };
    }
}
