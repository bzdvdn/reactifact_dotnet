namespace Reactifact;

/// <summary>Per-case retrieval metrics and retrieved ids.</summary>
public sealed record RetrievalCaseResult
{
    /// <summary>Case name (or query).</summary>
    public string Name { get; init; } = "";
    /// <summary>Metric values keyed by recall/precision/mrr/ndcg/hit_rate.</summary>
    public IReadOnlyDictionary<string, double> Metrics { get; init; } = new Dictionary<string, double>();
    /// <summary>Unique retrieved ids in rank order.</summary>
    public IReadOnlyList<string> Retrieved { get; init; } = [];
    /// <summary>True when the case had no relevant ids and was skipped.</summary>
    public bool Skipped { get; init; }
}
