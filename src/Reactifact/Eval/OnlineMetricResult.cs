namespace Reactifact;

/// <summary>One named metric score recorded for an online-evaluated run.</summary>
/// <param name="Name">Metric name.</param>
/// <param name="Score">Score in 0..1.</param>
public sealed record OnlineMetricResult(string Name, double Score);
