namespace Reactifact;

/// <summary>Policy check over typed artifact data at the commit boundary.</summary>
public interface IGuardrail
{
    /// <summary>Stable guardrail name used in decisions and violations.</summary>
    string Name { get; }

    /// <summary>Checks one artifact payload against the read-only context.</summary>
    GuardrailDecision Check(object? data, IReadOnlyContext context);
}
