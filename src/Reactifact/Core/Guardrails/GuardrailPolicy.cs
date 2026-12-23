namespace Reactifact;

/// <summary>
/// Ordered guardrails plus the default handling of a deferred violation.
/// Redactions are applied in order and checking continues on the redacted data.
/// </summary>
public sealed class GuardrailPolicy
{
    private readonly IReadOnlyList<IGuardrail> _guardrails;

    /// <summary>Creates a policy over an ordered guardrail list.</summary>
    /// <param name="guardrails">Guardrails evaluated in order.</param>
    /// <param name="onViolation">How deferred violations are resolved (default block).</param>
    public GuardrailPolicy(IEnumerable<IGuardrail> guardrails, GuardrailAction onViolation = GuardrailAction.Block)
    {
        ArgumentNullException.ThrowIfNull(guardrails);
        if (onViolation is not (GuardrailAction.Block or GuardrailAction.Flag or GuardrailAction.Redact))
        {
            throw new ArgumentOutOfRangeException(nameof(onViolation), "onViolation must be Block, Flag or Redact");
        }
        _guardrails = guardrails.ToArray();
        OnViolation = onViolation;
    }

    /// <summary>Configured guardrails in evaluation order.</summary>
    public IReadOnlyList<IGuardrail> Guardrails => _guardrails;

    /// <summary>Default action applied to <see cref="GuardrailAction.Violation"/> decisions.</summary>
    public GuardrailAction OnViolation { get; }

    /// <summary>Evaluates every guardrail in order; the first hard verdict wins.</summary>
    /// <param name="data">Artifact payload to check or rewrite.</param>
    /// <param name="context">Read-only view of the current context.</param>
    public GuardrailDecision Evaluate(object? data, IReadOnlyContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var current = data;
        foreach (var guardrail in _guardrails)
        {
            var decision = guardrail.Check(current, context);
            if (decision.Action == GuardrailAction.Allow)
            {
                continue;
            }
            if (decision.Action == GuardrailAction.Redact)
            {
                current = decision.Data ?? current;
                continue;
            }
            var action = decision.Action == GuardrailAction.Violation ? OnViolation : decision.Action;
            return decision with
            {
                Action = action,
                Data = current,
                Guardrail = string.IsNullOrEmpty(decision.Guardrail) ? guardrail.Name : decision.Guardrail,
            };
        }
        return !ReferenceEquals(current, data)
            ? new GuardrailDecision { Action = GuardrailAction.Redact, Reason = "redacted", Data = current }
            : new GuardrailDecision();
    }
}
