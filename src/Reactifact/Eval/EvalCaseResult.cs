namespace Reactifact;

/// <summary>Result of one dataset case.</summary>
public sealed record EvalCaseResult
{
    /// <summary>Case id from <see cref="EvalCase{TInput, TExpected}.Id"/>.</summary>
    public string CaseId { get; init; } = "";

    /// <summary>True when the scenario and metric both succeeded and the metric passed.</summary>
    public bool Passed { get; init; }

    /// <summary>The metric result, when the scenario and actual-value extraction succeeded.</summary>
    public MetricResult? Metric { get; init; }

    /// <summary>Error message when the scenario failed or actual-value extraction threw.</summary>
    public string? Error { get; init; }

    /// <summary>Context hash of the scenario run, when it completed.</summary>
    public string? Hash { get; init; }

    /// <summary>The full scenario result, when the scenario ran successfully.</summary>
    public ScenarioResult? Result { get; init; }
}
