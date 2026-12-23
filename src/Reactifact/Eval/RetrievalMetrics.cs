namespace Reactifact;

/// <summary>Deterministic retrieval metrics (recall, precision, MRR, nDCG, hit rate).</summary>
public static class RetrievalMetrics
{
    /// <summary>Share of relevant identifiers present in the first <paramref name="k"/> results.</summary>
    public static double RecallAtK(IReadOnlyList<string> ranked, IReadOnlySet<string> relevant, int k)
    {
        if (relevant.Count == 0)
        {
            return 0.0;
        }
        var top = Unique(ranked).Take(k).ToArray();
        return (double)top.Count(relevant.Contains) / relevant.Count;
    }

    /// <summary>Share of the first <paramref name="k"/> slots filled by relevant identifiers.</summary>
    public static double PrecisionAtK(IReadOnlyList<string> ranked, IReadOnlySet<string> relevant, int k)
    {
        if (k < 1)
        {
            return 0.0;
        }
        var top = Unique(ranked).Take(k).ToArray();
        return (double)top.Count(relevant.Contains) / k;
    }

    /// <summary>1.0 when at least one relevant identifier is in the first <paramref name="k"/> results.</summary>
    public static double HitRateAtK(IReadOnlyList<string> ranked, IReadOnlySet<string> relevant, int k)
    {
        if (relevant.Count == 0)
        {
            return 0.0;
        }
        return Unique(ranked).Take(k).Any(relevant.Contains) ? 1.0 : 0.0;
    }

    /// <summary>Reciprocal rank of the first relevant identifier (0.0 when absent).</summary>
    public static double ReciprocalRank(IReadOnlyList<string> ranked, IReadOnlySet<string> relevant)
    {
        if (relevant.Count == 0)
        {
            return 0.0;
        }
        var position = 1;
        foreach (var item in Unique(ranked))
        {
            if (relevant.Contains(item))
            {
                return 1.0 / position;
            }
            position++;
        }
        return 0.0;
    }

    /// <summary>Normalized discounted cumulative gain with graded relevance.</summary>
    public static double NdcgAtK(IReadOnlyList<string> ranked, IReadOnlyDictionary<string, double> gains, int k)
    {
        if (gains.Count == 0 || k < 1)
        {
            return 0.0;
        }
        var top = Unique(ranked).Take(k).ToArray();
        var dcg = 0.0;
        for (var index = 0; index < top.Length; index++)
        {
            if (gains.TryGetValue(top[index], out var gain))
            {
                dcg += gain / Math.Log2(index + 2);
            }
        }
        var ideal = gains.Values.OrderByDescending(value => value).Take(k).ToArray();
        var idcg = 0.0;
        for (var index = 0; index < ideal.Length; index++)
        {
            idcg += ideal[index] / Math.Log2(index + 2);
        }
        return idcg > 0 ? dcg / idcg : 0.0;
    }

    internal static IReadOnlyList<string> Unique(IReadOnlyList<string> ranked)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<string>(ranked.Count);
        foreach (var item in ranked)
        {
            if (seen.Add(item))
            {
                result.Add(item);
            }
        }
        return result;
    }
}
