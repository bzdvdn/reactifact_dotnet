using System.Globalization;
using System.Text.RegularExpressions;
using Reactifact.AI;

namespace Reactifact.Support;

/// <summary>Deterministic reply composition and LLM prose safety checks.</summary>
internal static class SupportReplyComposer
{
    // Literal numeric/currency tokens as the formatter wrote them (no digit
    // or separator normalization): "$89.00", "CHF 89.00", "1,000", "1.000".
    private static readonly Regex NumberTokenPattern = new(
        @"(?:(?:[A-Z]{3}\s*)?[$€£]\s*|[A-Z]{3}\s+)?\d[\d,]*(?:\.\d+)?",
        RegexOptions.Compiled);

    public static string Money(double amount, string currency) =>
        SupportDomain.Money(amount, currency);

    public static string DeterministicReply(
        Decision decision,
        Order order,
        Policy policy,
        ApprovalDecision? manager = null)
    {
        if (decision.Reason.StartsWith("I can help with a refund", StringComparison.Ordinal) ||
            decision.Reason.StartsWith("I couldn't find order", StringComparison.Ordinal))
        {
            return decision.Reason;
        }
        var amount = Money(decision.Amount, decision.Currency);
        var citations = string.Join(", ", policy.Citations);
        if (citations.Length == 0)
        {
            citations = "refund policy";
        }
        if (manager is not null && decision.NeedsApproval)
        {
            if (manager.Allows)
            {
                return $"A manager approved your {amount} refund for order {decision.OrderId} ({order.Item}). " +
                       $"It will be returned to your original payment method in 3–5 business days. Policy: {citations}.";
            }
            return $"A manager reviewed the request for order {decision.OrderId} and did not approve the {amount} refund. " +
                   $"Reason: {manager.Reason ?? "no reason recorded"}.";
        }
        if (!decision.Approved)
        {
            return $"{decision.Reason} If you think this is a mistake, I can ask a manager to review it.";
        }
        return $"Your {amount} refund for order {decision.OrderId} ({order.Item}) is approved. " +
               $"It will be returned to your original payment method in 3–5 business days. Policy: {citations}.";
    }

    public static async Task<string> ComposeAsync(
        ILLMProvider? provider,
        Decision decision,
        Order order,
        Policy policy,
        ApprovalDecision? manager,
        CancellationToken cancellationToken)
    {
        var baseline = DeterministicReply(decision, order, policy, manager);
        if (provider is null)
        {
            return baseline;
        }
        try
        {
            var response = await provider.CompleteAsync(new LLMRequest
            {
                SystemPrompt =
                    "You are a concise, warm support agent. Rephrase the verified answer. " +
                    "Do not invent numbers, dates, or policy terms. Keep the exact order id and amount.",
                Messages = [LLMMessage.User(baseline)],
                MaxOutputTokens = 400,
            }, cancellationToken).ConfigureAwait(false);
            var text = response.Message.Content;
            if (string.IsNullOrWhiteSpace(text))
            {
                return baseline;
            }
            var required = new[] { decision.OrderId, Money(decision.Amount, decision.Currency) };
            if (!required.All(token => text.Contains(token, StringComparison.Ordinal)))
            {
                return baseline;
            }
            // Compare against the formatter's own literal tokens with exact
            // multiplicity/length. This rejects extra/reformatted numbers
            // ("$1,000", "€89.00"), repeated units ("$89.00 ... $89.00") and
            // bare duplicates while keeping locale/separator semantics in the
            // single formatter.
            return SameLiteralNumberTokens(text, baseline) ? text : baseline;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            return baseline;
        }
    }

    private static Dictionary<string, int> LiteralNumberTokens(string text)
    {
        var tokens = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (Match match in NumberTokenPattern.Matches(text))
        {
            tokens[match.Value] = tokens.TryGetValue(match.Value, out var count) ? count + 1 : 1;
        }
        return tokens;
    }

    private static bool SameLiteralNumberTokens(string left, string right)
    {
        var leftTokens = LiteralNumberTokens(left);
        var rightTokens = LiteralNumberTokens(right);
        return leftTokens.Count == rightTokens.Count &&
               leftTokens.All(pair => rightTokens.TryGetValue(pair.Key, out var count) && count == pair.Value);
    }

    public static Reply BuildReply(
        Decision decision,
        Policy policy,
        string text,
        bool escalated,
        bool? approvedOverride = null,
        ApprovalState? approvalState = null,
        string approvalHashCanonicalization = "") => new()
        {
            OrderId = decision.OrderId,
            QueryId = decision.QueryId,
            Text = text,
            Amount = decision.Amount,
            Currency = decision.Currency,
            Approved = approvedOverride ?? decision.Approved,
            NeedsApproval = false,
            Citations = policy.Citations,
            Escalated = escalated,
            ApprovalState = approvalState,
            ApprovalHashCanonicalization = approvalHashCanonicalization,
        };
}
