using System.Text;

namespace Reactifact;

/// <summary>Aggregated retrieval evaluation report.</summary>
public sealed class RetrievalReport
{
    /// <summary>Creates a report.</summary>
    public RetrievalReport(int k, IReadOnlyList<RetrievalCaseResult> cases)
    {
        K = k;
        Cases = cases;
    }

    /// <summary>Cutoff used for @k metrics.</summary>
    public int K { get; }

    /// <summary>Per-case results.</summary>
    public IReadOnlyList<RetrievalCaseResult> Cases { get; }

    /// <summary>Mean metric values across non-skipped cases.</summary>
    public IReadOnlyDictionary<string, double> Aggregate()
    {
        var scored = Cases.Where(item => !item.Skipped).ToArray();
        var metricNames = new[] { "recall", "precision", "mrr", "ndcg", "hit_rate" };
        return metricNames.ToDictionary(
            name => name,
            name => scored.Length == 0 ? 0.0 : scored.Average(item => item.Metrics.GetValueOrDefault(name)),
            StringComparer.Ordinal);
    }

    /// <summary>Throws <see cref="RetrievalAssertionException"/> when any threshold is not met.</summary>
    public void AssertPassed(IReadOnlyDictionary<string, double> thresholds)
    {
        ArgumentNullException.ThrowIfNull(thresholds);
        var aggregate = Aggregate();
        var failures = thresholds
            .Where(pair => aggregate.GetValueOrDefault(pair.Key) < pair.Value)
            .Select(pair => $"{pair.Key}={aggregate.GetValueOrDefault(pair.Key):F3} < {pair.Value:F3}")
            .ToArray();
        if (failures.Length > 0)
        {
            throw new RetrievalAssertionException("retrieval thresholds not met: " + string.Join(", ", failures), this);
        }
    }

    /// <summary>Human-readable report.</summary>
    public string Render()
    {
        var builder = new StringBuilder($"retrieval · k={K}\n");
        foreach (var pair in Aggregate().OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            builder.Append('\n').Append(pair.Key).Append(": ").Append(pair.Value.ToString("F3"));
        }
        return builder.ToString();
    }
}
