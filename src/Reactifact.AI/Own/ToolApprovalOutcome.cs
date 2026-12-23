namespace Reactifact.AI;

/// <summary>Decision for a tool call that requires human approval.</summary>
public enum ToolApprovalOutcome
{
    /// <summary>The call may execute.</summary>
    Approved,

    /// <summary>The call is rejected; the model receives an error tool result.</summary>
    Denied,

    /// <summary>Approval is pending; the tool loop pauses and can be resumed later.</summary>
    Pending,
}
