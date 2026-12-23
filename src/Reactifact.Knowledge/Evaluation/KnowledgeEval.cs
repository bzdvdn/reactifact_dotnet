namespace Reactifact.Knowledge;

/// <summary>Retrieval evaluation helpers wired to a <see cref="KnowledgePipeline"/>.</summary>
public static class KnowledgeEval
{
    /// <summary>Evaluates pipeline retrieval against cases (document key by default).</summary>
    public static ValueTask<RetrievalReport> EvaluatePipelineAsync(
        KnowledgePipeline pipeline,
        IReadOnlyList<RetrievalCase> cases,
        int k = 5,
        Func<SearchHit, string>? key = null,
        bool hybrid = false,
        IReadOnlyDictionary<string, string>? filters = null,
        IReadOnlyList<string>? principals = null,
        double? minScore = null,
        int? maxPerDocument = null,
        MMR? mmr = null,
        KnowledgeReranker? rerank = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(pipeline);
        ArgumentNullException.ThrowIfNull(cases);
        var selector = key ?? KnowledgeQuery.DocumentKey;
        return RetrievalEvaluator.EvaluateAsync(cases, async (query, limit, token) =>
        {
            var hits = await pipeline.QueryAsync(
                query, limit, filters, hybrid, principals, minScore, rerank, maxPerDocument, mmr,
                cancellationToken: token).ConfigureAwait(false);
            return hits.Select(selector).ToArray();
        }, k, cancellationToken);
    }

    /// <summary>Document-level relevance key.</summary>
    public static string DocumentKey(SearchHit hit) => KnowledgeQuery.DocumentKey(hit);

    /// <summary>Chunk-level relevance key.</summary>
    public static string ChunkKey(SearchHit hit) => KnowledgeQuery.ChunkKey(hit);
}
