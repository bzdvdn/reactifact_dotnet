using System.Text.RegularExpressions;

namespace Reactifact.DevOps;

/// <summary>Destructive production changes must cite a CHG-… change ticket.</summary>
public sealed class ProductionChangeGuardrail : IGuardrail
{
    private static readonly Regex Destructive = new(
        @"(?i)\b(delete|drop|wipe|truncate|destroy|terminate|rm\s+-rf)\b",
        RegexOptions.CultureInvariant);

    private static readonly Regex Prod = new(
        @"(?i)\b(prod|production)\b", RegexOptions.CultureInvariant);

    private static readonly Regex Ticket = new(
        @"\bCHG-\d+\b", RegexOptions.CultureInvariant);

    /// <summary>Creates the guardrail.</summary>
    /// <param name="requireTicket">When true, a CHG- ticket is required (default true).</param>
    public ProductionChangeGuardrail(bool requireTicket = true)
    {
        RequireTicket = requireTicket;
    }

    /// <summary>Whether a CHG- ticket is required.</summary>
    public bool RequireTicket { get; }

    /// <inheritdoc />
    public string Name => "production_change";

    /// <inheritdoc />
    public GuardrailDecision Check(object? data, IReadOnlyContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var text = DevOpsGuardrailPayload.TextOf(data);
        if (text is null || !(Destructive.IsMatch(text) && Prod.IsMatch(text)))
        {
            return new GuardrailDecision { Guardrail = Name };
        }
        if (RequireTicket && Ticket.IsMatch(text))
        {
            return new GuardrailDecision { Guardrail = Name };
        }
        return new GuardrailDecision
        {
            Action = GuardrailAction.Violation,
            Reason = "destructive change to production requires a CHG-… ticket",
            Guardrail = Name,
        };
    }
}
