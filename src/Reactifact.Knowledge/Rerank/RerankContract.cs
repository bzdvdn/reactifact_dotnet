namespace Reactifact.Knowledge;

/// <summary>Default prompts and output contract for LLM-based reranking.</summary>
public static class RerankContract
{
    /// <summary>Machine-readable output instruction preserved by custom prompts.</summary>
    public const string OutputContract =
        "Return a single JSON object {\"order\": [1, 2, ...]} listing every " +
        "excerpt number exactly once, most relevant first. No prose, no markdown.";

    /// <summary>Default rerank system prompt.</summary>
    public const string DefaultSystem = "You rank excerpts by relevance to a query. " + OutputContract;
}
