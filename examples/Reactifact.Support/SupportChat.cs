namespace Reactifact.Support;

public static class SupportChat
{
    public static object Seed(string message) => SupportFlow.SeedQuestion(message);

    public static string Reply(RunResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        return TerminalReply(result.Context);
    }

    public static string TerminalReply(IReadOnlyContext context)
    {
        var pending = context.LatestPendingQuestion();
        if (pending is not null)
        {
            return pending.Data.Question;
        }
        return context.Latest<Reply>()?.Data.Text ?? "No reply assembled.";
    }

    public static object? PendingAnswer(string message, string answerTypeId)
    {
        if (!string.Equals(answerTypeId, ArtifactTypes.IdOf<ApprovalDecision>(), StringComparison.Ordinal))
        {
            return null;
        }
        return ParseDecision(message);
    }

    public static ApprovalDecision? ParseDecision(string message)
    {
        var text = message.Trim();
        if (text.Length == 0)
        {
            return null;
        }
        var lower = text.ToLowerInvariant();
        if (lower.Contains("no", StringComparison.Ordinal) ||
            lower.Contains("deny", StringComparison.Ordinal) ||
            lower.Contains("reject", StringComparison.Ordinal) ||
            lower.Contains("decline", StringComparison.Ordinal))
        {
            return new ApprovalDecision(false, text);
        }
        if (lower.Contains("yes", StringComparison.Ordinal) ||
            lower.Contains("approve", StringComparison.Ordinal) ||
            lower.Contains("ok", StringComparison.Ordinal) ||
            lower.Contains("confirm", StringComparison.Ordinal) ||
            lower.Contains("allow", StringComparison.Ordinal))
        {
            return new ApprovalDecision(true, text);
        }
        return null;
    }

    public static object? State(RunResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        var context = result.Context;
        var messages = new List<Dictionary<string, object?>>();
        foreach (var artifact in context.ListAll())
        {
            switch (artifact.Data)
            {
                case Question question:
                    messages.Add(new Dictionary<string, object?>
                    {
                        ["role"] = "user",
                        ["text"] = question.Text,
                    });
                    break;
                case Reply reply:
                    messages.Add(new Dictionary<string, object?>
                    {
                        ["role"] = "assistant",
                        ["text"] = reply.Text,
                    });
                    break;
            }
        }
        var pending = context.LatestPendingQuestion();
        if (pending is not null)
        {
            messages.Add(new Dictionary<string, object?>
            {
                ["role"] = "assistant",
                ["text"] = pending.Data.Question,
                ["waiting"] = true,
            });
        }
        var last = context.Latest<Reply>()?.Data;
        var decision = context.Latest<Decision>()?.Data;
        Dictionary<string, object?>? lastPayload = null;
        if (pending is not null && decision is not null)
        {
            var notes = pending.Data.Notes;
            lastPayload = new Dictionary<string, object?>
            {
                ["order_id"] = decision.OrderId,
                ["text"] = pending.Data.Question,
                ["amount"] = decision.Amount,
                ["currency"] = decision.Currency,
                ["approved"] = false,
                ["needs_approval"] = decision.NeedsApproval,
                ["escalated"] = false,
                ["citations"] = notes is not null && notes.TryGetValue("citations", out var cites) ? cites : Array.Empty<object?>(),
            };
        }
        else if (last is not null)
        {
            lastPayload = new Dictionary<string, object?>
            {
                ["order_id"] = last.OrderId,
                ["text"] = last.Text,
                ["amount"] = last.Amount,
                ["currency"] = last.Currency,
                ["approved"] = last.Approved,
                ["escalated"] = last.Escalated,
                ["approval_state"] = last.ApprovalState?.ToString().ToLowerInvariant(),
                ["approval_hash_canonicalization"] = last.ApprovalHashCanonicalization,
                ["citations"] = last.Citations,
            };
        }
        return new Dictionary<string, object?>
        {
            ["messages"] = messages,
            ["waiting"] = pending is not null,
            ["last"] = lastPayload,
        };
    }
}
