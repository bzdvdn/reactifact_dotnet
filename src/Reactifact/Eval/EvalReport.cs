using System.Text.Json;

namespace Reactifact;

/// <summary>Aggregated result of running an eval dataset.</summary>
public sealed class EvalReport
{
    internal EvalReport(string name, IReadOnlyList<EvalCaseResult> cases)
    {
        Name = name;
        Cases = cases;
    }

    /// <summary>Dataset name.</summary>
    public string Name { get; }

    /// <summary>Per-case results in dataset order.</summary>
    public IReadOnlyList<EvalCaseResult> Cases { get; }

    /// <summary>Total number of cases.</summary>
    public int Total => Cases.Count;

    /// <summary>Number of passed cases.</summary>
    public int Passed => Cases.Count(result => result.Passed);

    /// <summary>Number of failed cases.</summary>
    public int Failed => Total - Passed;

    /// <summary>Fraction of passed cases (1.0 for an empty dataset).</summary>
    public double PassRate => Total == 0 ? 1.0 : (double)Passed / Total;

    /// <summary>Mean metric score across cases; cases without a metric count as 0.</summary>
    public double MeanScore => Total == 0 ? 1.0 : Cases.Average(result => result.Metric?.Score ?? 0.0);

    /// <summary>True when every case passed.</summary>
    public bool AllPassed => Failed == 0;

    /// <summary>Throws <see cref="EvalFailedException"/> when at least one case failed.</summary>
    public void EnsurePassed()
    {
        if (!AllPassed)
        {
            throw new EvalFailedException(this);
        }
    }

    /// <summary>Serializes a deterministic summary report (counts, per-case metric, detail, error and hash).</summary>
    public string ToJson()
    {
        var payload = new Dictionary<string, object?>
        {
            ["name"] = Name,
            ["total"] = Total,
            ["passed"] = Passed,
            ["failed"] = Failed,
            ["passRate"] = PassRate,
            ["meanScore"] = MeanScore,
            ["cases"] = Cases.Select(result => new Dictionary<string, object?>
            {
                ["caseId"] = result.CaseId,
                ["passed"] = result.Passed,
                ["score"] = result.Metric?.Score,
                ["metric"] = result.Metric?.Name,
                ["detail"] = result.Metric?.Detail ?? result.Error,
                ["error"] = result.Error,
                ["hash"] = result.Hash,
            }).ToArray(),
        };
        return JsonSerializer.Serialize(payload, JsonDefaults.Options) + "\n";
    }
}
