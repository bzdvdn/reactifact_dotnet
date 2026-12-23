namespace Reactifact.AI;

/// <summary>Action returned by a declarative tool policy.</summary>
public enum ToolPolicyAction
{
    /// <summary>The call may execute.</summary>
    Allow,

    /// <summary>The call is forbidden.</summary>
    Deny,

    /// <summary>The call requires approval before execution.</summary>
    Approve,
}
