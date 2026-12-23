namespace Reactifact;

/// <summary>One guardrail's verdict on an artifact payload.</summary>
public sealed record GuardrailDecision
{
    /// <summary>Verdict action.</summary>
    public GuardrailAction Action { get; init; } = GuardrailAction.Allow;

    /// <summary>Human-readable explanation (empty for allow).</summary>
    public string Reason { get; init; } = "";

    /// <summary>Replacement payload for <see cref="GuardrailAction.Redact"/>.</summary>
    public object? Data { get; init; }

    /// <summary>Name of the guardrail that produced the decision.</summary>
    public string Guardrail { get; init; } = "";
}
