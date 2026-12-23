namespace Reactifact.Knowledge;

/// <summary>Structured LLM rerank response: 1-based excerpt indices in relevance order.</summary>
/// <param name="Order">Excerpt numbers.</param>
public sealed record RerankOrder(IReadOnlyList<int>? Order = null);
