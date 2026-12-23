namespace Reactifact;

/// <summary>Raised when a guardrail blocks an agent-produced artifact.</summary>
public sealed class GuardrailViolation : Exception
{
    /// <summary>Creates a guardrail violation.</summary>
    /// <param name="guardrail">Guardrail name that blocked the payload.</param>
    /// <param name="reason">Human-readable reason.</param>
    /// <param name="artifactType">Artifact type name, when known.</param>
    public GuardrailViolation(string guardrail, string reason, string artifactType = "")
        : base($"guardrail '{guardrail}' blocked{(string.IsNullOrEmpty(artifactType) ? "" : $" '{artifactType}'")}: {reason}")
    {
        Guardrail = guardrail;
        Reason = reason;
        ArtifactType = artifactType;
    }

    /// <summary>Guardrail name that blocked the payload.</summary>
    public string Guardrail { get; }

    /// <summary>Human-readable reason.</summary>
    public string Reason { get; }

    /// <summary>Artifact type name, when known.</summary>
    public string ArtifactType { get; }
}
