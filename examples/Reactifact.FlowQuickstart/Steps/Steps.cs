namespace Reactifact.FlowQuickstartExample;

/// <summary>Typed steps for the flow quickstart.</summary>
internal static class FlowQuickstartSteps
{
    [Node]
    public static PolicyCheck Check(Artifact<Ticket> ticket)
    {
        var text = ticket.Data.Text;
        var covered = text.Contains("refund", StringComparison.OrdinalIgnoreCase);
        return new PolicyCheck(covered ? "refund" : "other", covered);
    }

    [Node]
    public static Decision Decide(Artifact<PolicyCheck> check) =>
        new(check.Data.Covered ? "approve" : "escalate");

    [Node]
    public static NodeOutput<Reply> DraftReply(Artifact<Decision> decision, Artifact<Ticket> ticket) =>
        NodeOutput.Create(
            new Reply($"{decision.Data.Verdict}: {ticket.Data.Text}"),
            id: $"reply:{ticket.Data.Text.Length}",
            links: [new ProvenanceLink(Relations.SupportedBy, decision.Id)]);
}
