namespace Reactifact;

/// <summary>Lifecycle outcome of applying a human approval to a bound decision.</summary>
public enum ApprovalState
{
    /// <summary>The approval matches the current decision and was accepted.</summary>
    Approved,

    /// <summary>The human rejected the decision.</summary>
    Rejected,

    /// <summary>The bound decision changed while the approval was pending.</summary>
    Stale,

    /// <summary>The approval request expired before it was applied.</summary>
    Expired,

    /// <summary>Binding or hash metadata is absent or uses an unsupported verifier.</summary>
    Unverifiable,
}
