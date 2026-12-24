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

    /// <summary>
    /// Builds retrieval cases from an eval dataset. By default the query comes
    /// from a string input (or a string <c>Query</c> property) and relevant ids
    /// from a string, string sequence, graded-gain map or <c>Relevant</c>
    /// property; cases without either are skipped.
    /// </summary>
    public static IReadOnlyList<RetrievalCase> CasesFromDataset<TInput, TExpected>(
        EvalDataset<TInput, TExpected> dataset,
        Func<TInput, string?>? query = null,
        Func<TExpected, IReadOnlyList<string>?>? relevant = null)
    {
        ArgumentNullException.ThrowIfNull(dataset);
        var cases = new List<RetrievalCase>();
        foreach (var item in dataset.Cases)
        {
            var queryText = query is not null ? query(item.Input) : DefaultQuery(item.Input);
            if (string.IsNullOrWhiteSpace(queryText))
            {
                continue;
            }
            if (relevant is not null)
            {
                var ids = relevant(item.Expected);
                if (ids is null)
                {
                    continue;
                }
                cases.Add(new RetrievalCase(queryText, ids, item.Id));
                continue;
            }
            if (item.Expected is IReadOnlyDictionary<string, double> gains)
            {
                cases.Add(new RetrievalCase(queryText, gains, item.Id));
            }
            else if (item.Expected is string single)
            {
                cases.Add(new RetrievalCase(queryText, [single], item.Id));
            }
            else if (item.Expected is IEnumerable<string> many)
            {
                cases.Add(new RetrievalCase(queryText, many, item.Id));
            }
            else
            {
                var fallback = ReadPropertyValue(item.Expected, "Relevant");
                var ids = fallback switch
                {
                    string text => new[] { text },
                    IEnumerable<string> sequence => sequence.ToArray(),
                    _ => null,
                };
                if (ids is not null)
                {
                    cases.Add(new RetrievalCase(queryText, ids, item.Id));
                }
            }
        }
        return cases;
    }

    /// <summary>Document-level relevance key.</summary>
    public static string DocumentKey(SearchHit hit) => KnowledgeQuery.DocumentKey(hit);

    /// <summary>Chunk-level relevance key.</summary>
    public static string ChunkKey(SearchHit hit) => KnowledgeQuery.ChunkKey(hit);

    private static string? DefaultQuery<TInput>(TInput input) =>
        input switch
        {
            null => null,
            string text => text,
            _ => ReadStringProperty(input, "Query"),
        };

    private static string? ReadStringProperty(object? value, string name) =>
        ReadPropertyValue(value, name) as string;

    private static object? ReadPropertyValue(object? value, string name)
    {
        if (value is null)
        {
            return null;
        }
        var property = value.GetType().GetProperty(name,
            System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance |
            System.Reflection.BindingFlags.IgnoreCase);
        return property?.GetValue(value);
    }
}
