namespace Reactifact.Knowledge;

/// <summary>Reciprocal Rank Fusion for hybrid dense + keyword retrieval.</summary>
public static class ReciprocalRankFusion
{
    /// <summary>Merges ranked hit lists into one fused ranking.</summary>
    public static IReadOnlyList<SearchHit> Fuse(int k, params IReadOnlyList<SearchHit>[] rankings)
    {
        ArgumentNullException.ThrowIfNull(rankings);
        var fused = new Dictionary<(string Uri, string Text), double>();
        var representatives = new Dictionary<(string Uri, string Text), SearchHit>();
        foreach (var ranking in rankings)
        {
            for (var index = 0; index < ranking.Count; index++)
            {
                var hit = ranking[index];
                var key = (hit.SourceUri, hit.Text);
                fused[key] = fused.GetValueOrDefault(key) + 1.0 / (k + index + 1);
                if (!representatives.TryGetValue(key, out var previous))
                {
                    representatives[key] = hit;
                    continue;
                }
                representatives[key] = previous with
                {
                    DenseRank = previous.DenseRank ?? hit.DenseRank,
                    KeywordRank = previous.KeywordRank ?? hit.KeywordRank,
                };
            }
        }
        return fused.OrderByDescending(pair => pair.Value)
            .Select(pair => representatives[pair.Key] with { Score = pair.Value, ScoreKind = "rrf" })
            .ToArray();
    }
}
