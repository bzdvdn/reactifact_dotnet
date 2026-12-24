namespace Reactifact;

/// <summary>One static flow validation warning (non-fatal diagnostic).</summary>
/// <param name="Severity">Issue severity, currently <c>warning</c>.</param>
/// <param name="Code">Machine-readable issue code.</param>
/// <param name="Message">Human-readable explanation.</param>
/// <param name="Node">Affected node name, when applicable.</param>
/// <param name="Artifact">Affected artifact type name, when applicable.</param>
public sealed record FlowValidationIssue(
    string Severity,
    string Code,
    string Message,
    string Node = "",
    string Artifact = "");
