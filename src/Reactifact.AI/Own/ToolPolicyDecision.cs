namespace Reactifact.AI;

/// <summary>Result of evaluating a tool call against a <see cref="IToolPolicy"/>.</summary>
/// <param name="Action">Policy action.</param>
/// <param name="Reason">Human-readable reason.</param>
/// <param name="Code">Stable reason code, for example ALLOWED, FORBIDDEN or APPROVAL_REQUIRED.</param>
/// <param name="Policy">Policy name that produced the decision.</param>
public sealed record ToolPolicyDecision(
    ToolPolicyAction Action,
    string Reason = "",
    string Code = "",
    string Policy = "")
{
    /// <summary>True when the call is allowed.</summary>
    public bool Allowed => Action == ToolPolicyAction.Allow;
}
