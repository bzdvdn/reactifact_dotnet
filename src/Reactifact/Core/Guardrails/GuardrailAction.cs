namespace Reactifact;

/// <summary>Verdict a guardrail returns for one artifact payload.</summary>
public enum GuardrailAction
{
    /// <summary>Allow the payload unchanged.</summary>
    Allow,

    /// <summary>Defer the final verdict to the policy's violation mode.</summary>
    Violation,

    /// <summary>Replace the payload with the decision's redacted data.</summary>
    Redact,

    /// <summary>Block the payload regardless of the policy default.</summary>
    Block,

    /// <summary>Record the match and let the payload through.</summary>
    Flag,
}
