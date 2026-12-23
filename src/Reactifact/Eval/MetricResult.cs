namespace Reactifact;

/// <summary>Result of one deterministic evaluation metric.</summary>
/// <param name="Name">Metric name, for example <c>exact_match</c> or <c>citation_f1</c>.</param>
/// <param name="Score">Score in the range 0..1.</param>
/// <param name="Passed">True when <paramref name="Score"/> meets the configured threshold.</param>
/// <param name="Detail">Optional human-readable explanation of a mismatch.</param>
public sealed record MetricResult(string Name, double Score, bool Passed, string? Detail = null);
