namespace Reactifact.MedicLabExample;

/// <summary>Chat hooks and projections for the interactive hypothesis laboratory.</summary>
public static class MedicLabChat
{
    /// <summary>Default chat session id.</summary>
    public const string SessionId = "medic-lab";

    /// <summary>Builds the interactive chat facade.</summary>
    public static Chat BuildChat(ISessionStore? store = null, ITraceStore? traceStore = null) =>
        new(MedicLabExample.BuildApplication(interactive: true, traceStore), new ChatConfig
        {
            Store = store ?? new InMemorySessionStore(),
            SeedFactory = (message, sessionId) => new Question(message, sessionId),
            PendingAnswerFactory = PendingAnswer,
            ReplyFactory = Reply,
            DataFactory = State,
            HistoryFactory = History,
        });

    /// <summary>Parses a valid steering reply; invalid text keeps the question pending.</summary>
    public static object? PendingAnswer(string message, string answerTypeId)
    {
        if (!string.Equals(answerTypeId, ArtifactTypes.IdOf(typeof(SteerDecision)), StringComparison.Ordinal))
        {
            return null;
        }
        return MedicLabSteps.IsSteerReply(message)
            ? new SteerDecision(message.Trim())
            : null;
    }

    /// <summary>Pending question while steering, otherwise the latest report answer.</summary>
    public static string Reply(RunResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        var pending = result.Context.LatestPendingQuestion();
        if (pending is not null)
        {
            return pending.Data.Question;
        }
        return result.Context.List<ResearchReport>().LastOrDefault()?.Data.Answer
               ?? "No research report was produced.";
    }

    /// <summary>UI state projection for the current turn.</summary>
    public static object State(RunResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        var context = result.Context;
        var pending = context.LatestPendingQuestion();
        var report = context.List<ResearchReport>().LastOrDefault()?.Data;
        return new Dictionary<string, object?>
        {
            ["waiting"] = pending is not null,
            ["pending_question"] = pending?.Data.Question,
            ["reply"] = report?.Answer ?? pending?.Data.Question ?? "",
            ["report"] = report,
            ["hypotheses"] = context.List<Hypothesis>()
                .Where(hypothesis => hypothesis.Data.QuestionId == (pending?.Data.Notes?["question_id"] as string ?? ""))
                .Select(hypothesis => new Dictionary<string, object?>
                {
                    ["id"] = hypothesis.Id,
                    ["statement"] = hypothesis.Data.Statement,
                    ["status"] = hypothesis.Data.Status,
                    ["score"] = hypothesis.Data.Score,
                    ["round"] = hypothesis.Data.Round,
                    ["supports"] = hypothesis.Data.Supports,
                    ["contradicts"] = hypothesis.Data.Contradicts,
                }).ToArray(),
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
                case Question question:
                    messages.Add(new Dictionary<string, object?> { ["role"] = "user", ["text"] = question.Text });
                    break;
                case ResearchReport report:
                    messages.Add(new Dictionary<string, object?> { ["role"] = "assistant", ["text"] = report.Answer });
                    break;
            }
        }
        var pending = context.LatestPendingQuestion();
        var latest = context.List<ResearchReport>().LastOrDefault()?.Data;
        return new Dictionary<string, object?>
        {
            ["messages"] = messages,
            ["waiting"] = pending is not null,
            ["pending_question"] = pending?.Data.Question,
            ["report"] = latest,
        };
    }
}
