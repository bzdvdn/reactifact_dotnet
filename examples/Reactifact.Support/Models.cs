namespace Reactifact.Support;

public sealed record Question(string Text, string OrderId = "");

public sealed record Order
{
    public string OrderId { get; init; } = "";
    public string QueryId { get; init; } = "";
    public string Customer { get; init; } = "";
    public string Item { get; init; } = "";
    public double Total { get; init; }
    public string Currency { get; init; } = "USD";
    public string Status { get; init; } = "delivered";
    public int DaysSinceDelivery { get; init; }
}

public sealed record Policy
{
    public string OrderId { get; init; } = "";
    public string QueryId { get; init; } = "";
    public string Text { get; init; } = "";
    public IReadOnlyList<string> Citations { get; init; } = [];
    public int WindowDays { get; init; } = 30;
    public double AutoRefundLimit { get; init; } = 100;
    public string Currency { get; init; } = "USD";
    public string PolicyVersion { get; init; } = "";
    public int ApprovalTtlSeconds { get; init; } = 3600;
}

public sealed record Decision
{
    public string OrderId { get; init; } = "";
    public string QueryId { get; init; } = "";
    public bool Approved { get; init; }
    public bool NeedsApproval { get; init; }
    public double Amount { get; init; }
    public string Currency { get; init; } = "USD";
    public string Reason { get; init; } = "";
    public int WindowDays { get; init; }
    public double AutoRefundLimit { get; init; }
    public string PolicyVersion { get; init; } = "";
    public string RefundKey { get; init; } = "";
}

public enum ApprovalState
{
    Approved,
    Rejected,
    Stale,
    Expired,
    /// <summary>Valid pre-tag approval verified with the frozen legacy canonicalizer.</summary>
    Legacy,
    /// <summary>Binding/hash metadata is absent or uses an unsupported verifier.</summary>
    Unverifiable,
}

public sealed record Reply
{
    public string OrderId { get; init; } = "";
    public string QueryId { get; init; } = "";
    public string Text { get; init; } = "";
    public double Amount { get; init; }
    public string Currency { get; init; } = "USD";
    public bool Approved { get; init; }
    public bool NeedsApproval { get; init; }
    public IReadOnlyList<string> Citations { get; init; } = [];
    public bool Escalated { get; init; }
    /// <summary>Outcome of applying a human approval; null for replies without HITL.</summary>
    public ApprovalState? ApprovalState { get; init; }
    /// <summary>Canonicalization tag that verified the approval hash, if verification ran.</summary>
    public string ApprovalHashCanonicalization { get; init; } = "";
}

public sealed record ApprovalDecision(bool Approved, string? Reason = null)
{
    public bool Allows => Approved;
}
