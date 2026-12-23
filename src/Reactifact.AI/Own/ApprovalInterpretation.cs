namespace Reactifact.AI;

/// <summary>Deterministic interpretation of a human approval message.</summary>
/// <param name="Approved">True approved, false denied, null needs clarification.</param>
/// <param name="Reason">Original message text or clarification reason.</param>
/// <param name="PolicyHash">Stable hash of the approval policy description.</param>
public sealed record ApprovalInterpretation(bool? Approved, string Reason, string PolicyHash)
{
    /// <summary>True when the message was not clearly an approval or denial.</summary>
    public bool NeedsClarification => Approved is null;
}
