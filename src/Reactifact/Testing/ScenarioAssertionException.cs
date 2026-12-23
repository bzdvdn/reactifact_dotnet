namespace Reactifact;

/// <summary>Thrown when one or more <see cref="Scenario"/> expectations fail.</summary>
/// <param name="scenario">Scenario name.</param>
/// <param name="failures">Human-readable failure messages.</param>
/// <param name="result">The scenario result that was checked.</param>
public sealed class ScenarioAssertionException(string scenario, IReadOnlyList<string> failures, ScenarioResult result)
    : Exception($"scenario '{scenario}' failed: " + string.Join("; ", failures))
{
    /// <summary>Scenario name.</summary>
    public string Scenario { get; } = scenario;

    /// <summary>Human-readable failure messages.</summary>
    public IReadOnlyList<string> Failures { get; } = failures;

    /// <summary>The scenario result that was checked.</summary>
    public ScenarioResult Result { get; } = result;
}
