using Reactifact;
using Reactifact.AI;

namespace Reactifact.KnowledgeExample;

/// <summary>Terminal reply and transcript projection for the knowledge assistant.</summary>
public static class KnowledgeAssistant
{
    /// <summary>Builds the assistant application over per-user resources.</summary>
    public static Application BuildApplication(
        ILLMProvider? provider,
        KnowledgeBackend? backend = null,
        ITraceStore? traceStore = null)
    {
        backend ??= KnowledgeBackend.Build();
        var resources = KnowledgeResources.Build(provider, backend);
        return KnowledgeFlow.BuildFlow().BuildApplication(new RunConfig
        {
            Resources = resources,
            Budget = new Budget { MaxRuns = 200 },
            MaxConcurrency = 4,
            Traces = true,
            TraceStore = traceStore,
        });
    }

    /// <summary>Terminal reply: Answer → ChatReply → insufficient → fallback.</summary>
    public static string TerminalReply(RunResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        var context = result.Context;
        var query = context.List<UserQuery>().LastOrDefault();
        var queryId = query?.Id ?? "";
        var answer = context.List<Answer>().LastOrDefault(item => item.Data.QueryId == queryId);
        if (answer is not null)
        {
            return answer.Data.Text;
        }
        var reply = context.List<ChatReply>().LastOrDefault(item => item.Data.QueryId == queryId);
        if (reply is not null)
        {
            return reply.Data.Text;
        }
        var turn = context.List<ResearchTurn>().LastOrDefault(item => item.Data.QueryId == queryId);
        if (turn?.Data.Status == "insufficient")
        {
            return "Nothing found in the documentation. Rephrase your question.";
        }
        return "Failed to assemble an answer. Try rephrasing the question.";
    }

    /// <summary>UI state for the current turn: reply, sources, claims and calculations.</summary>
    public static object State(RunResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        var context = result.Context;
        var query = context.List<UserQuery>().LastOrDefault();
        var queryId = query?.Id ?? "";
        var answer = context.List<Answer>().LastOrDefault(item => item.Data.QueryId == queryId);
        var reply = context.List<ChatReply>().LastOrDefault(item => item.Data.QueryId == queryId);
        var turn = context.List<ResearchTurn>().LastOrDefault(item => item.Data.QueryId == queryId);
        var claims = context.List<Claim>().Where(item => item.Data.QueryId == queryId)
            .Select(item => new Dictionary<string, object?>
            {
                ["text"] = item.Data.Text,
                ["confidence"] = item.Data.Confidence,
                ["status"] = item.Data.Conflict ? "conflict" : item.Data.Status,
            }).ToArray();
        var calculations = context.List<Calculation>().Where(item => item.Data.QueryId == queryId)
            .Select(item => new Dictionary<string, object?>
            {
                ["description"] = item.Data.Description,
                ["value"] = item.Data.Value,
                ["column"] = item.Data.Column,
            }).ToArray();
        var text = answer?.Data.Text
                   ?? reply?.Data.Text
                   ?? (turn?.Data.Status == "insufficient"
                       ? "Nothing found in the documentation. Rephrase your question."
                       : "Failed to assemble an answer. Try rephrasing the question.");
        return new Dictionary<string, object?>
        {
            ["reply"] = text,
            ["waiting"] = false,
            ["sources"] = answer?.Data.Sources ?? [],
            ["claims"] = claims,
            ["calculations"] = calculations,
            ["insufficient"] = turn?.Data.Status == "insufficient" && answer is null && reply is null,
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
                case UserQuery query:
                    messages.Add(new Dictionary<string, object?> { ["role"] = "user", ["text"] = query.Text });
                    break;
                case ChatReply reply:
                    messages.Add(new Dictionary<string, object?> { ["role"] = "assistant", ["text"] = reply.Text });
                    break;
                case Answer answer:
                    var text = answer.Text;
                    if (answer.Sources.Count > 0)
                    {
                        text += "\n\nSources:\n" + string.Join("\n", answer.Sources.Select(source => $"• {source}"));
                    }
                    messages.Add(new Dictionary<string, object?> { ["role"] = "assistant", ["text"] = text });
                    break;
            }
        }
        return new Dictionary<string, object?>
        {
            ["messages"] = messages,
            ["waiting"] = false,
            ["reply"] = messages.Count > 0 ? messages[^1]["text"] : "",
        };
    }

    /// <summary>Creates a chat facade over the assistant with persistent sessions.</summary>
    public static Chat BuildChat(
        ISessionStore store,
        ILLMProvider? provider,
        KnowledgeBackend backend,
        ITraceStore? traceStore = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(backend);
        var app = BuildApplication(provider, backend, traceStore);
        return new Chat(app, new ChatConfig
        {
            Store = store,
            SeedFactory = (message, sessionId) => new UserQuery(message, sessionId),
            ReplyFactory = TerminalReply,
            DataFactory = State,
            HistoryFactory = History,
            Memory = new ChatMemory
            {
                MessageTypes = [typeof(UserQuery), typeof(ChatReply), typeof(Answer)],
                Keep = 500,
            },
        });
    }
}
