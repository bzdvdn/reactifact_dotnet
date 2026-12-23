using System.Text;
using Reactifact.AI;

namespace Reactifact.Knowledge;

/// <summary>Reranker delegate: query, candidate hits, final top-k, cancellation -> ranked hits.</summary>
public delegate ValueTask<IReadOnlyList<SearchHit>> KnowledgeReranker(
    string query,
    IReadOnlyList<SearchHit> hits,
    int topK,
    CancellationToken cancellationToken = default);

/// <summary>Optional LLM-backed reranker over the core chat provider; fails soft.</summary>
public static class LlmReranker
{
    /// <summary>Creates a reranker that reorders over-fetched candidates with an LLM.</summary>
    public static KnowledgeReranker Create(
        ILLMProvider llm,
        string? systemPrompt = null,
        string instructions = "",
        Func<string, IReadOnlyList<SearchHit>, int, string>? userPrompt = null,
        int maxExcerptChars = 2000,
        double temperature = 0.0,
        Action<Exception>? onError = null)
    {
        ArgumentNullException.ThrowIfNull(llm);
        var system = systemPrompt ?? RerankContract.DefaultSystem;
        if (!string.IsNullOrWhiteSpace(instructions))
        {
            system = $"{system}\n\nDomain instructions:\n{instructions.Trim()}";
        }
        return async (query, hits, topK, cancellationToken) =>
        {
            if (hits.Count == 0)
            {
                return [];
            }
            var prompt = userPrompt is not null
                ? userPrompt(query, hits, topK)
                : RenderPrompt(query, hits, maxExcerptChars);
            try
            {
                var request = new LLMRequest
                {
                    Messages = [LLMMessage.User(prompt)],
                    SystemPrompt = system,
                    Temperature = temperature,
                };
                var parsed = await StructuredLLM.CompleteAsync<RerankOrder>(
                    llm, request, maxAttempts: 2, cancellationToken: cancellationToken).ConfigureAwait(false);
                var order = parsed.Order ?? throw new ConfigException("rerank response has no order array");
                var indices = order.Select(number => number - 1).ToArray();
                if (indices.Length != hits.Count ||
                    indices.Distinct().Count() != hits.Count ||
                    indices.Any(index => index < 0 || index >= hits.Count))
                {
                    throw new ConfigException(
                        $"rerank response is not a permutation of 1..{hits.Count}: [{string.Join(", ", order)}]");
                }
                return indices.Select(index => hits[index]).Take(topK).ToArray();
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                onError?.Invoke(ex);
                return hits.Take(topK).ToArray();
            }
        };
    }

    /// <summary>Renders the default numbered excerpt prompt.</summary>
    public static string RenderPrompt(string query, IReadOnlyList<SearchHit> hits, int maxExcerptChars = 2000)
    {
        var builder = new StringBuilder($"Query: {query}\n\nExcerpts:\n");
        for (var index = 0; index < hits.Count; index++)
        {
            if (index > 0)
            {
                builder.Append("\n\n");
            }
            var text = hits[index].Text.Trim();
            if (text.Length > maxExcerptChars)
            {
                text = text[..maxExcerptChars].TrimEnd() + "…";
            }
            builder.Append('[').Append(index + 1).Append("]\n").Append(text);
        }
        return builder.ToString();
    }
}
