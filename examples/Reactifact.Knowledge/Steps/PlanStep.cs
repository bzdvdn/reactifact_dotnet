using Reactifact.AI;

namespace Reactifact.KnowledgeExample;

/// <summary>Planner step: classify the query as research, greeting or direct answer.</summary>
internal static class KnowledgePlanStep
{
    [Node]
    public static async Task<IKnowledgeRouteResult> Run(
        Artifact<UserQuery> query,
        Progress progress,
        RuntimeResources resources,
        CancellationToken cancellationToken)
    {
        var text = query.Data.Text.Trim();
        if (KnowledgeCommon.RequiresResearch(text))
        {
            progress.Report("Question requires a documentation search", ProgressKind.Agent);
            return new ResearchTurn(query.Id, text, "researching");
        }
        if (KnowledgeCommon.IsGreeting(text))
        {
            progress.Report("Replying to the greeting", ProgressKind.Agent);
            return new ChatReply(query.Id, KnowledgeCommon.GreetingText, "greeting");
        }
        progress.Report("Replying from general knowledge", ProgressKind.Agent);
        var provider = resources.TryGet<ILLMProvider>();
        var body = await KnowledgeCompletion.CompleteAsync<AnswerBody>(provider, $"""
            Answer concisely and to the point:
            {text}
            """, cancellationToken).ConfigureAwait(false);
        var reply = body?.Text.Trim() is { Length: > 0 } value
            ? value
            : "This question doesn't require consulting the documentation.";
        return new ChatReply(query.Id, reply, "direct");
    }
}
