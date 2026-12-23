namespace Reactifact;

/// <summary>Per-run online evaluation result.</summary>
public sealed record OnlineEvalResult
{
    /// <summary>Trace/run id.</summary>
    public string TraceId { get; init; } = "";
    /// <summary>Metrics that produced a score.</summary>
    public IReadOnlyList<OnlineMetricResult> Metrics { get; init; } = [];
    /// <summary>Evaluator names that were skipped (returned null).</summary>
    public IReadOnlyList<string> Skipped { get; init; } = [];
    /// <summary>Mean score across recorded metrics (0 when empty).</summary>
    public double Overall => Metrics.Count == 0 ? 0.0 : Metrics.Average(metric => metric.Score);
}
