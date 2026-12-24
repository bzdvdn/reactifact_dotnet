using Reactifact;
using Reactifact.AI;
using Reactifact.Support;
using SupportQuestion = Reactifact.Support.Question;

namespace Reactifact.Tests;

public class SupportHardeningTests
{
    [Fact]
    public void Support_Refund_Key_Is_Stable_Across_Policy_Versions()
    {
        var order = new Order
        {
            OrderId = "ORD-1042",
            Item = "AeroPress",
            Total = 89.0,
            Currency = "USD",
            Status = "delivered",
            DaysSinceDelivery = 3,
        };
        var policyA = new Policy
        {
            OrderId = order.OrderId,
            WindowDays = 30,
            AutoRefundLimit = 100.0,
            Currency = "USD",
            PolicyVersion = "p1",
        };
        var policyB = policyA with { PolicyVersion = "p2" };
        var first = SupportFlow.Decide(order, policyA, "order:ORD-1042");
        var second = SupportFlow.Decide(order, policyB, "order:ORD-1042");
        Assert.Equal("refund:ORD-1042", first.RefundKey);
        Assert.Equal(first.RefundKey, second.RefundKey);
        Assert.NotEqual(first.PolicyVersion, second.PolicyVersion);
    }

    [Fact]
    public void Support_Approval_State_Is_Decision_Bound_And_Ttl_Aware()
    {
        var context = new Context();
        var decision = new Decision
        {
            OrderId = "ORD-1",
            Approved = true,
            NeedsApproval = true,
            Amount = 349.0,
            Currency = "USD",
            Reason = "over limit",
            WindowDays = 30,
            AutoRefundLimit = 100.0,
            PolicyVersion = "p1",
            RefundKey = "refund:ORD-1",
        };
        var decisionArtifact = context.Create(decision, "decision:ORD-1");
        var notes = new Dictionary<string, object?>
        {
            ["decision_id"] = decisionArtifact.Id,
            ["decision_hash"] = Audit.DataHash(decision),
            ["decision_hash_algorithm"] = Audit.HashAlgorithm,
            ["decision_hash_canonicalization"] = Audit.CanonicalizationVersion,
            ["ttl_seconds"] = 3600,
        };
        var pending = context.Create(
            new PendingQuestion
            {
                Question = "approve?",
                Kind = QuestionKind.Approval,
                Status = QuestionStatus.Answered,
                Resolution = "yes",
                Notes = notes,
            },
            "approval:decision:ORD-1");
        Assert.Null(SupportFlow.GetApprovalState(pending, decisionArtifact));
        Assert.Equal("", SupportFlow.ApprovalRejection(pending, decisionArtifact));

        var expiredAt = pending.CreatedAt.AddSeconds(3601);
        Assert.Equal(ApprovalState.Expired, SupportFlow.GetApprovalState(pending, decisionArtifact, expiredAt));
        Assert.Contains("expired", SupportFlow.ApprovalRejection(pending, decisionArtifact, expiredAt));

        var foreignNotes = new Dictionary<string, object?>(notes)
        {
            ["decision_hash_canonicalization"] = "future-v9",
        };
        var foreign = context.Update(pending, pending.Data with { Notes = foreignNotes });
        Assert.Equal(ApprovalState.Stale, SupportFlow.GetApprovalState(foreign, decisionArtifact));
        Assert.Contains("canonicalization", SupportFlow.ApprovalRejection(foreign, decisionArtifact));

        var changed = context.Update(decisionArtifact, decision with { Amount = decision.Amount + 100.0 });
        Assert.Equal(ApprovalState.Stale, SupportFlow.GetApprovalState(pending, changed));
        Assert.Contains("changed", SupportFlow.ApprovalRejection(pending, changed));
    }

    [Fact]
    public async Task Support_Finalize_Records_Stale_Approval_State_Not_Rejection()
    {
        var app = SupportFlow.BuildApplication(traces: true);
        var context = new Context();
        context.Create(new SupportQuestion("I'd like a refund for ORD-2087.", "ORD-2087"), "q-stale");
        var waiting = await app.RunAsync(context);
        var pending = Assert.Single(waiting.Context.PendingQuestions());
        var decisionArtifact = waiting.Context.Require<Decision>("decision:ORD-2087");
        waiting.Context.Update(decisionArtifact, decisionArtifact.Data with { Amount = 400.0 });
        waiting.Context.ResolveQuestion(pending.Id, new ApprovalDecision(true, "approve"));

        var result = await app.RunAsync(waiting.Context);

        var reply = result.Require<Reply>().Data;
        Assert.Equal(ApprovalState.Stale, reply.ApprovalState);
        Assert.False(reply.Approved);
        Assert.Contains("couldn't apply", reply.Text);
        Assert.Contains("changed", reply.Text);
    }

    [Fact]
    public async Task Support_Rejects_Fabricated_Numeric_And_Currency_Tokens()
    {
        var cases = new (string Text, string? Forbidden)[]
        {
            ("Polished: refund $999.00 for order ORD-1042 approved.", "$999.00"),
            ("Polished: your $89.00 refund is approved.", "Polished:"),
            ("Polished: refund $89.00 for order ORD-1042; fees bring it to $1,000.", "$1,000"),
            ("Polished: refund $89.00 (€89.00) for order ORD-1042 approved.", "€89.00"),
        };
        foreach (var (text, forbidden) in cases)
        {
            var llm = new FakeLLMProvider();
            llm.Enqueue(LLMResponse.Text(text, "fake"));
            var app = SupportFlow.BuildApplication(provider: llm, traces: false);
            var context = new Context();
            context.Create(SupportChat.Seed("refund ORD-1042"));
            var result = await app.RunAsync(context);
            var decision = result.Require<Decision>().Data;
            var reply = result.Require<Reply>().Data;
            Assert.Equal(89.0, decision.Amount);
            Assert.Equal(decision.Amount, reply.Amount);
            Assert.Equal("ORD-1042", decision.OrderId);
            Assert.Equal(decision.OrderId, reply.OrderId);
            Assert.Contains("$89.00", reply.Text);
            Assert.Contains("ORD-1042", reply.Text);
            Assert.DoesNotContain("Polished:", reply.Text);
            if (forbidden is not null)
            {
                Assert.DoesNotContain(forbidden, reply.Text);
            }
        }
    }
}
