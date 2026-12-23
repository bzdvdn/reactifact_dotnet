using System.Text.Json;

namespace Reactifact;

/// <summary>Outcome of one online-evaluation batch over sampled traces.</summary>
public sealed record OnlineReport
{
    /// <summary>Per-run results in scoring order.</summary>
    public IReadOnlyList<OnlineEvalResult> Results { get; init; } = [];
    /// <summary>Number of sampled traces.</summary>
    public int Sampled { get; init; }
    /// <summary>Number of traces with at least one scored metric.</summary>
    public int Evaluated { get; init; }
    /// <summary>Number of traces where every evaluator was skipped.</summary>
    public int Skipped { get; init; }
    /// <summary>Number of run annotations written.</summary>
    public int Annotated { get; init; }
    /// <summary>Number of runs below the pass threshold.</summary>
    public int Failed { get; init; }

    /// <summary>Mean of per-run overall scores; 0 when no results.</summary>
    public double Overall => Results.Count == 0 ? 0.0 : Results.Average(result => result.Overall);

    /// <summary>Mean score per metric name across the batch.</summary>
    public IReadOnlyDictionary<string, double> Aggregate()
    {
        var scores = new Dictionary<string, List<double>>(StringComparer.Ordinal);
        foreach (var result in Results)
        {
            foreach (var metric in result.Metrics)
            {
                if (!scores.TryGetValue(metric.Name, out var values))
                {
                    values = [];
                    scores[metric.Name] = values;
                }
                values.Add(metric.Score);
            }
        }
        return scores.OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .ToDictionary(pair => pair.Key, pair => Math.Round(pair.Value.Average(), 4), StringComparer.Ordinal);
    }

    /// <summary>Serializes the report to a JSON-friendly dictionary.</summary>
    public Dictionary<string, object?> ToDictionary() => new()
    {
        ["sampled"] = Sampled,
        ["evaluated"] = Evaluated,
        ["skipped"] = Skipped,
        ["annotated"] = Annotated,
        ["failed"] = Failed,
        ["overall"] = Math.Round(Overall, 4),
        ["aggregate"] = Aggregate(),
        ["results"] = Results.Select(result => new Dictionary<string, object?>
        {
            ["caseId"] = result.TraceId,
            ["overall"] = Math.Round(result.Overall, 4),
            ["metrics"] = result.Metrics.Select(metric => new Dictionary<string, object?>
            {
                ["name"] = metric.Name,
                ["score"] = metric.Score,
            }).ToArray(),
            ["skipped"] = result.Skipped,
        }).ToArray(),
    };

    /// <summary>Serializes the report as pretty JSON.</summary>
    public string ToJson() => JsonSerializer.Serialize(ToDictionary(),
        new JsonSerializerOptions(JsonDefaults.Options) { WriteIndented = true }) + "\n";

    /// <summary>Renders a compact human-readable summary.</summary>
    public string Render()
    {
        var header = FormattableString.Invariant(
            $"online eval · {Evaluated}/{Sampled} scored · {Skipped} skipped · {Failed} failed · overall {Overall:F3}");
        var lines = new List<string> { header };
        foreach (var result in Results)
        {
            var metrics = string.Join(" ", result.Metrics.Select(metric =>
                FormattableString.Invariant($"{metric.Name}={metric.Score:F2}")));
            lines.Add($"  {result.TraceId}  {metrics}");
        }
        return string.Join("\n", lines);
    }
}
