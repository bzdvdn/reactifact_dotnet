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
        Assert.Equal(ApprovalState.Unverifiable, SupportFlow.GetApprovalState(foreign, decisionArtifact));
        Assert.Contains("canonicalization", SupportFlow.ApprovalRejection(foreign, decisionArtifact));

        var missingBinding = context.Update(
            pending,
            pending.Data with { Notes = new Dictionary<string, object?>() });
        Assert.Equal(ApprovalState.Unverifiable, SupportFlow.GetApprovalState(missingBinding, decisionArtifact));
        Assert.Contains("decision binding", SupportFlow.ApprovalRejection(missingBinding, decisionArtifact));

        var missingHashNotes = new Dictionary<string, object?>(notes);
        missingHashNotes.Remove("decision_hash");
        var missingHash = context.Update(pending, pending.Data with { Notes = missingHashNotes });
        Assert.Equal(ApprovalState.Unverifiable, SupportFlow.GetApprovalState(missingHash, decisionArtifact));
        Assert.Contains("decision hash", SupportFlow.ApprovalRejection(missingHash, decisionArtifact));

        var missingAlgorithmNotes = new Dictionary<string, object?>(notes);
        missingAlgorithmNotes.Remove("decision_hash_algorithm");
        var missingAlgorithm = context.Update(pending, pending.Data with { Notes = missingAlgorithmNotes });
        Assert.Equal(ApprovalState.Unverifiable, SupportFlow.GetApprovalState(missingAlgorithm, decisionArtifact));
        Assert.Contains("missing its hash algorithm", SupportFlow.ApprovalRejection(missingAlgorithm, decisionArtifact));
        Assert.Contains("re-ask or drain", SupportFlow.ApprovalRejection(missingAlgorithm, decisionArtifact));

        var missingCanonicalizationNotes = new Dictionary<string, object?>(notes);
        missingCanonicalizationNotes.Remove("decision_hash_canonicalization");
        var missingCanonicalization = context.Update(pending,
            pending.Data with { Notes = missingCanonicalizationNotes });
        Assert.Equal(ApprovalState.Unverifiable, SupportFlow.GetApprovalState(missingCanonicalization, decisionArtifact));
        Assert.Contains("missing its hash canonicalization",
            SupportFlow.ApprovalRejection(missingCanonicalization, decisionArtifact));

        var legacyNotes = new Dictionary<string, object?>(notes);
        legacyNotes.Remove("decision_hash_algorithm");
        legacyNotes.Remove("decision_hash_canonicalization");
        var legacy = context.Update(pending, pending.Data with { Notes = legacyNotes });
        Assert.Equal(ApprovalState.Legacy, SupportFlow.GetApprovalState(legacy, decisionArtifact));
        Assert.Equal("", SupportFlow.ApprovalRejection(legacy, decisionArtifact));

        var changed = context.Update(decisionArtifact, decision with { Amount = decision.Amount + 100.0 });
        Assert.Equal(ApprovalState.Stale, SupportFlow.GetApprovalState(pending, changed));
        Assert.Contains("changed", SupportFlow.ApprovalRejection(pending, changed));
    }

    [Fact]
    public async Task Support_Finalize_Records_Legacy_State_For_Untagged_Approval()
    {
        var app = SupportFlow.BuildApplication(traces: true);
        var context = new Context();
        context.Create(new SupportQuestion("I'd like a refund for ORD-2087.", "ORD-2087"), "q-legacy");
        var waiting = await app.RunAsync(context);
        var pending = Assert.Single(waiting.Context.PendingQuestions());
        var legacyNotes = new Dictionary<string, object?>(pending.Data.Notes!);
        legacyNotes.Remove("decision_hash_algorithm");
        legacyNotes.Remove("decision_hash_canonicalization");
        waiting.Context.Update(pending, pending.Data with { Notes = legacyNotes });
        waiting.Context.ResolveQuestion(pending.Id, new ApprovalDecision(true, "approve"));

        var result = await app.RunAsync(waiting.Context);

        var reply = result.Require<Reply>().Data;
        Assert.Equal(ApprovalState.Legacy, reply.ApprovalState);
        Assert.Equal(LegacyCanonicalJsonV1.CanonicalizationVersion, reply.ApprovalHashCanonicalization);
        Assert.True(reply.Approved);
        Assert.Contains("manager approved", reply.Text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Support_Finalize_Records_Unverifiable_Approval_Without_Auto_Apply()
    {
        var app = SupportFlow.BuildApplication(traces: true);
        var context = new Context();
        context.Create(new SupportQuestion("I'd like a refund for ORD-2087.", "ORD-2087"), "q-unverifiable");
        var waiting = await app.RunAsync(context);
        var pending = Assert.Single(waiting.Context.PendingQuestions());
        var unsignedNotes = new Dictionary<string, object?>(pending.Data.Notes!);
        unsignedNotes.Remove("decision_hash");
        waiting.Context.Update(pending, pending.Data with { Notes = unsignedNotes });
        waiting.Context.ResolveQuestion(pending.Id, new ApprovalDecision(true, "approve"));

        var result = await app.RunAsync(waiting.Context);

        var reply = result.Require<Reply>().Data;
        Assert.Equal(ApprovalState.Unverifiable, reply.ApprovalState);
        Assert.False(reply.Approved);
        Assert.Contains("couldn't verify", reply.Text);
        Assert.Contains("decision hash", reply.Text);
        Assert.Equal("", reply.ApprovalHashCanonicalization);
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
        Assert.Equal(Audit.CanonicalizationVersion, reply.ApprovalHashCanonicalization);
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
            ("Polished: refund $89.00 for order ORD-1042 in 3–5 business days; the $89.00 refund is approved.", null),
            ("Polished: refund $89.00 (89.00) for order ORD-1042 in 3–5 business days.", "(89.00)"),
            ("Polished: refund $89.00 for order ORD-1042 in 3–5 business days; fees $1.000.", "$1.000"),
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
            Assert.Equal(1, reply.Text.Split("$89.00").Length - 1);
            Assert.Contains("ORD-1042", reply.Text);
            Assert.DoesNotContain("Polished:", reply.Text);
            if (forbidden is not null)
            {
                Assert.DoesNotContain(forbidden, reply.Text);
            }
        }
    }
}
