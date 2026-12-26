namespace Reactifact.DevOps;

/// <summary>The DevOps guardrail policy: PII, secret redaction, injection and prod-change checks.</summary>
public static class DevOpsGuardrails
{
    /// <summary>Builds the ordered guardrail policy (redaction first, then injection/prod checks).</summary>
    public static GuardrailPolicy Policy(GuardrailAction onViolation = GuardrailAction.Block) =>
        new(
        [
            new PIIGuardrail(new RegexRedactor()),
            new SecretRedactionGuardrail(),
            new InjectionGuardrail(),
            new ProductionChangeGuardrail(),
        ], onViolation);

    /// <summary>Screens a raw user message before routing (guardrails normally run on produced artifacts).</summary>
    public static GuardrailDecision Screen(GuardrailPolicy policy, IReadOnlyContext context, string text)
    {
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentNullException.ThrowIfNull(context);
        var decision = policy.Evaluate(new UserMsg(text), context);
        if (decision.Action == GuardrailAction.Violation)
        {
            return decision with { Action = policy.OnViolation };
        }
        return decision;
    }
}
