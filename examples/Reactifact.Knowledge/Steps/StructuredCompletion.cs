using Reactifact.AI;

namespace Reactifact.KnowledgeExample;

/// <summary>Structured LLM completion helper shared by knowledge steps.</summary>
internal static class KnowledgeCompletion
{
    public static async ValueTask<T?> CompleteAsync<T>(
        ILLMProvider? provider,
        string user,
        CancellationToken cancellationToken) where T : class
    {
        if (provider is null)
        {
            return null;
        }
        try
        {
            var request = new LLMRequest
            {
                Messages = [LLMMessage.User(user)],
                MaxOutputTokens = 512,
            };
            return await StructuredLLM.CompleteAsync<T>(provider, request, maxAttempts: 2,
                cancellationToken: cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is LLMStructuredOutputException or LLMProviderException or HttpRequestException or InvalidOperationException)
        {
            return null;
        }
    }
}
