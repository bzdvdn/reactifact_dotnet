namespace Reactifact;

/// <summary>Evaluates a retriever against <see cref="RetrievalCase"/> cases.</summary>
public static class RetrievalEvaluator
{
    /// <summary>Runs every case through <paramref name="retrieve"/> and computes retrieval metrics.</summary>
    public static async ValueTask<RetrievalReport> EvaluateAsync(
        IReadOnlyList<RetrievalCase> cases,
        Func<string, int, CancellationToken, ValueTask<IReadOnlyList<string>>> retrieve,
        int k = 5,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(cases);
        ArgumentNullException.ThrowIfNull(retrieve);
        if (k < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(k), "k must be >= 1");
        }
        var results = new List<RetrievalCaseResult>(cases.Count);
        foreach (var item in cases)
        {
            var name = string.IsNullOrWhiteSpace(item.Name) ? item.Query : item.Name;
            var gains = item.Gains();
            if (gains.Count == 0)
            {
                results.Add(new RetrievalCaseResult { Name = name, Skipped = true });
                continue;
            }
            var items = await retrieve(item.Query, k, cancellationToken).ConfigureAwait(false);
            var ranked = RetrievalMetrics.Unique(items).Take(k).ToArray();
            var relevant = gains.Keys.ToHashSet(StringComparer.Ordinal);
            results.Add(new RetrievalCaseResult
            {
                Name = name,
                Retrieved = ranked,
                Metrics = new Dictionary<string, double>(StringComparer.Ordinal)
                {
                    ["recall"] = RetrievalMetrics.RecallAtK(ranked, relevant, k),
                    ["precision"] = RetrievalMetrics.PrecisionAtK(ranked, relevant, k),
                    ["mrr"] = RetrievalMetrics.ReciprocalRank(ranked, relevant),
                    ["ndcg"] = RetrievalMetrics.NdcgAtK(ranked, gains, k),
                    ["hit_rate"] = RetrievalMetrics.HitRateAtK(ranked, relevant, k),
                },
            });
        }
        return new RetrievalReport(k, results);
    }
}
