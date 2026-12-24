namespace Reactifact.ApprovalGateExample;
/// <summary>Deployment request.</summary>
public sealed record Request(string Text, string SessionId = "");
/// <summary>Free-text approval answer bridged into a typed artifact.</summary>
public sealed record Approval(bool Approved, string? Note = null)
{
    /// <summary>True when deployment is allowed.</summary>
    public bool Allows => Approved;
}
/// <summary>Deployment result.</summary>
public sealed record Deployment(string Text);
