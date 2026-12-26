using Reactifact.AI;

namespace Reactifact.WorkspacesExample;

/// <summary>Typed steps for the research workspace.</summary>
internal static class WorkspacesSteps
{
    [Node]
    public static async Task<ResearchReply> ResearchAnswer(
        Artifact<ResearchQuestion> question,
        RuntimeResources resources,
        CancellationToken cancellationToken)
    {
        var prompt = question.Data.Text;
        var provider = resources.TryGet<ILLMProvider>();
        if (provider is null)
        {
            return new ResearchReply(WorkspacesExample.OfflineReply);
        }
        try
        {
            var response = await provider.CompleteAsync(new LLMRequest
            {
                SystemPrompt = WorkspacesExample.ResearchSystem,
                Messages = [LLMMessage.User(prompt)],
            }, cancellationToken).ConfigureAwait(false);
            var text = response.Message.Content;
            return new ResearchReply(string.IsNullOrWhiteSpace(text) ? WorkspacesExample.OfflineReply : text);
        }
        catch (Exception ex) when (ex is LLMProviderException or HttpRequestException or InvalidOperationException)
        {
            return new ResearchReply($"{WorkspacesExample.OfflineReply} ({ex.Message})");
        }
    }
}
