namespace Reactifact.RepairExample;

/// <summary>Chat hooks and state projections for the interactive repair assistant.</summary>
public static class RepairChat
{
    /// <summary>Default chat session id.</summary>
    public const string SessionId = "repair";

    /// <summary>Fallback reply when no reply artifact exists.</summary>
    public const string FallbackReply = "Не удалось обработать запрос. Попробуйте ещё раз.";

    /// <summary>Builds the interactive session-backed chat.</summary>
    public static Chat BuildChat(
        ISessionStore? store = null,
        ITraceStore? traceStore = null,
        string? catalogPath = null,
        double? budgetOverride = null) =>
        new(RepairExample.BuildApplication(
                interactive: true,
                traceStore: traceStore,
                catalogPath: catalogPath,
                budgetOverride: budgetOverride),
            new ChatConfig
            {
                Store = store ?? new InMemorySessionStore(),
                SeedFactory = (message, _) => new UserMsg(message),
                PendingAnswerFactory = PendingAnswer,
                ReplyFactory = Reply,
                DataFactory = State,
                HistoryFactory = History,
            });

    /// <summary>Parses design/approval replies; invalid text keeps the question pending.</summary>
    public static object? PendingAnswer(string message, string answerTypeId)
    {
        var text = (message ?? "").Trim();
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }
        if (string.Equals(answerTypeId, ArtifactTypes.IdOf(typeof(DesignChoice)), StringComparison.Ordinal))
        {
            return new DesignChoice(text);
        }
        if (!string.Equals(answerTypeId, ArtifactTypes.IdOf(typeof(ApprovalDecision)), StringComparison.Ordinal))
        {
            return null;
        }
        var normalized = text.ToLowerInvariant();
        if (normalized is "да" or "yes" or "approve" or "ок" or "ok" or "согласовать" or "согласен")
        {
            return new ApprovalDecision(true);
        }
        if (normalized is "нет" or "no" or "reject" or "отмена" or "отклонить")
        {
            return new ApprovalDecision(false);
        }
        return null;
    }

    /// <summary>Pending question while waiting, otherwise the latest reply.</summary>
    public static string Reply(RunResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        var pending = result.Context.LatestPendingQuestion();
        if (pending is not null)
        {
            return pending.Data.Question;
        }
        return result.Context.List<ChatReply>().LastOrDefault()?.Data.Text ?? FallbackReply;
    }

    /// <summary>UI state projection for the current turn.</summary>
    public static object State(RunResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        var context = result.Context;
        var pending = context.LatestPendingQuestion();
        var project = context.List<Project>().LastOrDefault()?.Data;
        return new Dictionary<string, object?>
        {
            ["waiting"] = pending is not null,
            ["pending_question"] = pending?.Data.Question,
            ["reply"] = Reply(result),
            ["stage"] = project?.Stage ?? "",
            ["approved"] = project?.Approved ?? false,
            ["design"] = project?.DesignChoice ?? "",
            ["plan"] = project?.Plan,
            ["estimate"] = project?.Estimate,
        };
    }

    /// <summary>Persisted transcript projection for history/runs endpoints.</summary>
    public static object History(IReadOnlyContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var messages = new List<Dictionary<string, object?>>();
        foreach (var artifact in context.ListAll())
        {
            switch (artifact.Data)
            {
                case UserMsg message:
                    messages.Add(new Dictionary<string, object?> { ["role"] = "user", ["text"] = message.Text });
                    break;
                case ChatReply reply:
                    messages.Add(new Dictionary<string, object?> { ["role"] = "assistant", ["text"] = reply.Text });
                    break;
            }
        }
        var pending = context.LatestPendingQuestion();
        var project = context.List<Project>().LastOrDefault()?.Data;
        return new Dictionary<string, object?>
        {
            ["messages"] = messages,
            ["waiting"] = pending is not null,
            ["pending_question"] = pending?.Data.Question,
            ["stage"] = project?.Stage ?? "",
            ["approved"] = project?.Approved ?? false,
        };
    }
}
