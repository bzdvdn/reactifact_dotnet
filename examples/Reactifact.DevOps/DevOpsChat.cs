using System.Text.Json;
using Reactifact.AI;

namespace Reactifact.DevOps;

/// <summary>Chat hooks: guardrail screening, pending-question answers, replies and transcript projection.</summary>
public static class DevOpsChat
{
    static DevOpsChat()
    {
        ArtifactTypes.Register<ToolApprovalAnswer>();
        ArtifactTypes.Register<ToolClarifyAnswer>();
    }

    /// <summary>Creates the seed for a new user turn, screening it through guardrails first.</summary>
    public static object Seed(string message, string sessionId, RuntimeResources resources)
    {
        if (resources.Guardrails is { } policy)
        {
            var context = new Context(resources);
            var decision = DevOpsGuardrails.Screen(policy, context, message);
            if (decision.Action == GuardrailAction.Block)
            {
                var id = "refused:" + Hashing.ShortHash(message)[..8];
                return new ChatReply(id,
                    $"Request refused by a guardrail ({decision.Guardrail}): {decision.Reason}",
                    "denied");
            }
            if (decision.Action == GuardrailAction.Redact && decision.Data is UserMsg redacted)
            {
                return redacted with { SessionId = sessionId };
            }
        }
        return new UserMsg(message, sessionId);
    }

    /// <summary>Terminal reply: pending question wins, otherwise the latest ChatReply.</summary>
    public static string Reply(RunResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        var pending = result.Context.LatestPendingQuestion();
        if (pending is not null)
        {
            return pending.Data.Question;
        }
        return result.Context.Latest<ChatReply>()?.Data.Text
               ?? "Failed to assemble the answer. Try rephrasing the question.";
    }

    /// <summary>Answer factory for both approval and clarification pending questions.</summary>
    public static object? PendingAnswer(string message, string answerTypeId)
    {
        if (string.Equals(answerTypeId, ArtifactTypes.IdOf<ToolApprovalAnswer>(), StringComparison.Ordinal))
        {
            var interpretation = ApprovalInterpreter.Interpret(message);
            return interpretation.Approved is { } approved
                ? new ToolApprovalAnswer(approved, message)
                : null;
        }
        if (string.Equals(answerTypeId, ArtifactTypes.IdOf<ToolClarifyAnswer>(), StringComparison.Ordinal))
        {
            var answer = message.Trim();
            return answer.Length == 0 ? null : new ToolClarifyAnswer(answer);
        }
        return null;
    }

    /// <summary>Projects a persisted context into transcript/waiting/last-report state.</summary>
    public static object State(IReadOnlyContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var messages = new List<Dictionary<string, object?>>();
        foreach (var artifact in context.ListAll())
        {
            switch (artifact.Data)
            {
                case UserMsg user:
                    messages.Add(new Dictionary<string, object?>
                    {
                        ["role"] = "user",
                        ["text"] = user.Text,
                        ["session_id"] = user.SessionId,
                    });
                    break;
                case ChatReply reply:
                    messages.Add(new Dictionary<string, object?>
                    {
                        ["role"] = "assistant",
                        ["text"] = reply.Text,
                        ["kind"] = reply.Kind,
                    });
                    break;
            }
        }
        var pending = context.PendingQuestions().LastOrDefault();
        if (pending is not null)
        {
            messages.Add(new Dictionary<string, object?>
            {
                ["role"] = "assistant",
                ["text"] = pending.Data.Question,
                ["waiting"] = true,
            });
        }
        var report = context.ListAll()
            .Select(artifact => artifact.Data)
            .OfType<IDomainReport>()
            .LastOrDefault();
        return new Dictionary<string, object?>
        {
            ["messages"] = messages,
            ["waiting"] = pending is not null,
            ["pendingQuestion"] = pending?.Data.Question,
            ["last"] = report is null ? null : new Dictionary<string, object?>
            {
                ["system"] = report.GetType().Name.Replace("Report", "", StringComparison.Ordinal).ToLowerInvariant(),
                ["query_id"] = report.QueryId,
                ["text"] = report.Text,
            },
        };
    }

    /// <summary>Projects a run result into state (used by DataFactory).</summary>
    public static object State(RunResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        return State(result.Context);
    }
}
