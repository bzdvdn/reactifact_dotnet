namespace Reactifact.Knowledge;

/// <summary>Greedy Maximal Marginal Relevance selection over candidate vectors.</summary>
public static class MmrSelector
{
    /// <summary>Selects up to <paramref name="limit"/> hits balancing relevance and novelty.</summary>
    public static IReadOnlyList<SearchHit> Select(
        IReadOnlyList<float> queryVector,
        IReadOnlyList<SearchHit> hits,
        IReadOnlyList<IReadOnlyList<float>> vectors,
        int limit,
        double lambda)
    {
        if (limit < 1)
        {
            throw new ConfigException("MMR limit must be >= 1");
        }
        if (hits.Count != vectors.Count)
        {
            throw new ConfigException("MMR needs one vector per candidate hit");
        }
        if (hits.Count == 0)
        {
            return [];
        }
        var relevance = vectors.Select(vector => VectorMath.Cosine(queryVector, vector)).ToArray();
        var selected = new List<int>();
        var remaining = Enumerable.Range(0, hits.Count).ToList();
        while (remaining.Count > 0 && selected.Count < limit)
        {
            int best;
            if (selected.Count == 0)
            {
                best = remaining.OrderByDescending(index => relevance[index]).First();
            }
            else
            {
                var bestScore = double.NegativeInfinity;
                best = remaining[0];
                foreach (var index in remaining)
                {
                    var maxSimilarity = selected.Max(chosen => VectorMath.Cosine(vectors[index], vectors[chosen]));
                    var score = lambda * relevance[index] - (1 - lambda) * maxSimilarity;
                    if (score > bestScore)
                    {
                        bestScore = score;
                        best = index;
                    }
                }
            }
            selected.Add(best);
            remaining.Remove(best);
        }
        return selected.Select(index => hits[index]).ToArray();
    }
}
