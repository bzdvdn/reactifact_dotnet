namespace Reactifact;

/// <summary>Thrown when static validation of a flow fails.</summary>
/// <param name="errors">All validation errors found.</param>
public sealed class FlowValidationException(IReadOnlyList<string> errors)
    : Exception("flow validation failed: " + string.Join("; ", errors))
{
    /// <summary>All validation errors found.</summary>
    public IReadOnlyList<string> Errors { get; } = errors;
}
