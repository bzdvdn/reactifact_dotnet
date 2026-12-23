namespace Reactifact;

/// <summary>One named online evaluator returning a score in 0..1, or null to skip.</summary>
/// <param name="Name">Metric name.</param>
/// <param name="Evaluate">Scoring delegate.</param>
public sealed record OnlineEvalMetric(string Name, Func<OnlineEvalInput, double?> Evaluate);
