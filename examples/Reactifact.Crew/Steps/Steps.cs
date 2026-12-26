using Reactifact.AI;

namespace Reactifact.CrewExample;

/// <summary>Typed steps for the sequential support crew.</summary>
internal static class CrewSteps
{
    [Node]
    public static PolicyCheck Check(Artifact<Ticket> ticket)
    {
        var topic = ticket.Data.Text.Contains("refund", StringComparison.OrdinalIgnoreCase)
            ? "refund"
            : "other";
        return new PolicyCheck(topic, topic == "refund");
    }

    [Node]
    public static Decision Decide(Artifact<PolicyCheck> check) =>
        check.Data.Covered
            ? new Decision("approve", "refund policy covers this request")
            : new Decision("escalate", "needs a human review");

    [Node]
    public static async Task<Reply> DraftReply(
        Artifact<Decision> decision,
        Artifact<Ticket> ticket,
        RuntimeResources resources,
        CancellationToken cancellationToken)
    {
        var decisionData = decision.Data;
        var ticketData = ticket.Data;
        var llm = resources.TryGet<ILLMProvider>();
        string? text = null;
        if (llm is not null)
        {
            try
            {
                var response = await llm.CompleteAsync(new LLMRequest
                {
                    SystemPrompt = "You are a concise support agent. Explain the decision politely.",
                    Messages =
                    [
                        LLMMessage.User($"""
                            Ticket: {ticketData.Text}
                            Decision: {decisionData.Verdict} — {decisionData.Reason}
                            """),
                    ],
                }, cancellationToken).ConfigureAwait(false);
                text = response.Message.Content;
            }
            catch (Exception ex) when (ex is LLMProviderException or HttpRequestException or InvalidOperationException)
            {
                // Deterministic fallback below is authoritative.
            }
        }
        return new Reply(string.IsNullOrWhiteSpace(text)
            ? $"Decision: {decisionData.Verdict}. Reason: {decisionData.Reason}."
            : text);
    }
}
