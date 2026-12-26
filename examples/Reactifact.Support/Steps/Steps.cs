using System.Text.Json;
using Reactifact.AI;

namespace Reactifact.Support;

/// <summary>Typed [Node] step bodies for the Northstar support flow.</summary>
internal static class SupportSteps
{
    [Node]
    public static async Task<Linked<Order>> LookupOrder(
        Artifact<Question> question,
        Progress progress,
        RuntimeResources resources,
        CancellationToken cancellationToken)
    {
        progress.Report("Looking up the order…");
        progress.Report("Searching the refund policy…");
        var orderId = string.IsNullOrWhiteSpace(question.Data.OrderId)
            ? OrderRepository.OrderIdIn(question.Data.Text)
            : question.Data.OrderId.ToUpperInvariant();
        var tools = LLMTools.FromObject(new OrderTools(), resources);
        var catalog = new LLMToolCatalog(tools);
        Order? found = null;
        if (orderId.Length > 0)
        {
            var arguments = JsonSerializer.Serialize(new { orderId }, JsonDefaults.Options);
            found = await catalog.InvokeAsync(
                "fetch_order", arguments, resources, cancellationToken).ConfigureAwait(false) as Order;
        }
        var order = found is null
            ? new Order
            {
                OrderId = orderId,
                QueryId = question.Id,
                Status = orderId.Length == 0 ? "missing_id" : "not_found",
            }
            : found with { QueryId = question.Id };
        return new Linked<Order>(order, $"order:{order.OrderId}");
    }

    [Node]
    public static async Task<Linked<Policy>> RetrievePolicy(
        Artifact<Question> question,
        [FromService] PolicyBook book,
        CancellationToken cancellationToken)
    {
        var orderId = string.IsNullOrWhiteSpace(question.Data.OrderId)
            ? OrderRepository.OrderIdIn(question.Data.Text)
            : question.Data.OrderId.ToUpperInvariant();
        var policy = await book.LookupAsync(
            question.Data.Text, orderId, question.Id, cancellationToken).ConfigureAwait(false);
        return new Linked<Policy>(policy, $"policy:{(orderId.Length > 0 ? orderId : question.Id)}");
    }

    [Node]
    public static NodeOutput<Decision> Decide(
        Artifact<Order> order,
        Artifact<Policy> policy,
        Progress progress,
        IReadOnlyContext context)
    {
        progress.Report("Checking the refund window…");
        if (context.List<Decision>().Any(existing =>
                existing.Data.QueryId == order.Data.QueryId &&
                existing.Data.OrderId == order.Data.OrderId))
        {
            return NodeOutput<Decision>.None;
        }
        var decision = SupportDomain.Decide(order.Data, policy.Data);
        return NodeOutput.Create(decision, id: $"decision:{decision.OrderId}");
    }

    [Node]
    public static async Task<NodeOutput<Reply>> Reply(
        Artifact<Decision> decision,
        Artifact<Order> order,
        Artifact<Policy> policy,
        Progress progress,
        Human<Reply> human,
        RuntimeResources resources,
        CancellationToken cancellationToken)
    {
        if (decision.Data.NeedsApproval)
        {
            progress.Report("Waiting for manager approval…");
            var amount = SupportReplyComposer.Money(decision.Data.Amount, decision.Data.Currency);
            return human.Ask<ApprovalDecision>(
                $"A {amount} refund for order {decision.Data.OrderId} ({order.Data.Item}) " +
                $"exceeds the {SupportReplyComposer.Money(decision.Data.AutoRefundLimit, decision.Data.Currency)} auto-approval limit. " +
                "Manager approval is required — do you approve it?",
                QuestionKind.Approval,
                notes: new Dictionary<string, object?>
                {
                    ["order_id"] = decision.Data.OrderId,
                    ["amount"] = decision.Data.Amount,
                    ["currency"] = decision.Data.Currency,
                    ["decision_id"] = decision.Id,
                    ["decision_hash"] = Audit.DataHash(decision.Data),
                    ["decision_hash_algorithm"] = Audit.HashAlgorithm,
                    ["decision_hash_canonicalization"] = Audit.CanonicalizationVersion,
                    ["policy_version"] = decision.Data.PolicyVersion,
                    ["refund_key"] = decision.Data.RefundKey,
                    ["ttl_seconds"] = policy.Data.ApprovalTtlSeconds,
                    ["requested_at"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                    ["citations"] = policy.Data.Citations,
                },
                id: $"approval:{decision.Id}");
        }
        progress.Report("Composing the reply…");
        var text = await SupportReplyComposer.ComposeAsync(
            resources.Resolve<ILLMProvider>(),
            decision.Data,
            order.Data,
            policy.Data,
            manager: null,
            cancellationToken).ConfigureAwait(false);
        return NodeOutput.Create(
            SupportReplyComposer.BuildReply(decision.Data, policy.Data, text, escalated: false),
            id: $"reply:{decision.Id}");
    }

    [Node]
    public static async Task<NodeOutput<Reply>> Finalize(
        Artifact<ApprovalDecision> answer,
        Artifact<Decision> decision,
        Artifact<Order> order,
        Artifact<Policy> policy,
        Progress progress,
        IReadOnlyContext context,
        RuntimeResources resources,
        CancellationToken cancellationToken)
    {
        progress.Report(answer.Data.Allows ? "Finalizing the approved refund…" : "Recording the decision…");
        var questionId = SupportApproval.QuestionIdOf(answer.Id);
        var questionArtifact = questionId.Length > 0
            ? context.Get<PendingQuestion>(questionId)
            : null;
        var (state, problem, verifiedWith) = questionArtifact is null
            ? (ApprovalState.Stale, "the approval question is no longer available", "")
            : SupportApproval.Check(questionArtifact, decision);
        if (problem.Length > 0)
        {
            progress.Report("The approval no longer matches the decision…");
            var prefix = state == ApprovalState.Unverifiable
                ? "I couldn't verify that approval"
                : "I couldn't apply that approval";
            var invalid = new Reply
            {
                OrderId = decision.Data.OrderId,
                QueryId = decision.Data.QueryId,
                Text = $"{prefix}: {problem}.",
                Amount = decision.Data.Amount,
                Currency = decision.Data.Currency,
                Approved = false,
                NeedsApproval = false,
                Citations = policy.Data.Citations,
                Escalated = true,
                ApprovalState = state,
                ApprovalHashCanonicalization = verifiedWith,
            };
            return NodeOutput.Create(
                invalid,
                id: $"reply:invalid-approval:{decision.Id}",
                links:
                [
                    new ProvenanceLink(Relations.SupportedBy, decision),
                    new ProvenanceLink(Relations.SupportedBy, answer),
                ]);
        }
        var text = await SupportReplyComposer.ComposeAsync(
            resources.Resolve<ILLMProvider>(),
            decision.Data,
            order.Data,
            policy.Data,
            answer.Data,
            cancellationToken).ConfigureAwait(false);
        return NodeOutput.Create(
            SupportReplyComposer.BuildReply(decision.Data, policy.Data, text, escalated: true,
                approvedOverride: answer.Data.Allows,
                approvalState: state ?? (answer.Data.Allows ? ApprovalState.Approved : ApprovalState.Rejected),
                approvalHashCanonicalization: verifiedWith),
            id: $"reply:{decision.Id}");
    }
}
