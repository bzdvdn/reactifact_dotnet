using Reactifact.AI;

namespace Reactifact.StarterAppExample;

/// <summary>Typed steps for the starter app's structured, RAG and chat flows.</summary>
internal static class StarterAppSteps
{
    [Node]
    public static async Task<AnswerBody> StructuredAnswer(
        Artifact<Question> question,
        RuntimeResources resources,
        CancellationToken cancellationToken)
    {
        var q = question.Data.Text;
        var provider = resources.TryGet<ILLMProvider>();
        if (provider is null)
        {
            return new AnswerBody(StarterAppExample.OfflineReply);
        }
        try
        {
            var body = await StructuredLLM.CompleteAsync<AnswerBody>(
                provider,
                new LLMRequest
                {
                    SystemPrompt = "Answer the user's question in one short sentence.",
                    Messages = [LLMMessage.User(q)],
                },
                cancellationToken: cancellationToken).ConfigureAwait(false);
            return body;
        }
        catch (Exception ex) when (ex is LLMStructuredOutputException or LLMProviderException or HttpRequestException or InvalidOperationException)
        {
            return new AnswerBody(StarterAppExample.OfflineReply);
        }
    }

    [Node]
    public static async Task<NodeOutput<RagAnswer>> RagAnswer(
        Artifact<Question> question,
        IReadOnlyList<Artifact<Doc>> docs,
        RuntimeResources resources,
        CancellationToken cancellationToken)
    {
        var q = question.Data.Text;
        if (docs.Count == 0)
        {
            return new RagAnswer(StarterAppExample.OfflineReply, []);
        }
        var sources = docs.Select(doc => doc.Data.Locator)
            .Where(locator => !string.IsNullOrWhiteSpace(locator))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        var fallback = string.Join("\n\n", docs.Take(3).Select(doc => doc.Data.Text.Trim()));
        var provider = resources.TryGet<ILLMProvider>();
        var text = fallback;
        if (provider is not null)
        {
            try
            {
                var sourceBlocks = docs.Select(doc => $"""
                    [{doc.Data.Locator}]
                    {doc.Data.Text}
                    """);
                var prompt = string.Join("\n\n", sourceBlocks);
                var response = await provider.CompleteAsync(new LLMRequest
                {
                    SystemPrompt = StarterAppExample.RagSystem,
                    Messages = [LLMMessage.User($"""
                        Question: {q}

                        Sources:
                        {prompt}
                        """)],
                }, cancellationToken).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(response.Message.Content))
                {
                    text = response.Message.Content.Trim();
                }
            }
            catch (Exception ex) when (ex is LLMProviderException or HttpRequestException or InvalidOperationException)
            {
                // Deterministic passage fallback.
            }
        }
        return NodeOutput.Create(
            new RagAnswer(text, sources),
            links: docs.Select(doc => new ProvenanceLink(Relations.SupportedBy, doc.Id)).ToArray());
    }

    [Node]
    public static async Task<ChatReply> Reply(
        Artifact<Question> question,
        RuntimeResources resources,
        CancellationToken cancellationToken)
    {
        var text = question.Data.Text;
        var provider = resources.TryGet<ILLMProvider>();
        if (provider is not null)
        {
            try
            {
                var response = await provider.CompleteAsync(new LLMRequest
                {
                    SystemPrompt = "You are a concise, friendly assistant.",
                    Messages = [LLMMessage.User(text)],
                }, cancellationToken).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(response.Message.Content))
                {
                    return new ChatReply(response.Message.Content);
                }
            }
            catch (Exception ex) when (ex is LLMProviderException or HttpRequestException or InvalidOperationException)
            {
                // Offline fallback below.
            }
        }
        return new ChatReply(StarterAppExample.OfflineReply);
    }
}
