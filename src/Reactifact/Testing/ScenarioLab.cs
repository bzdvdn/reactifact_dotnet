namespace Reactifact;

/// <summary>Entry point for building and running scenarios against an application.</summary>
public sealed class ScenarioLab
{
    /// <summary>Creates a lab around a compiled application.</summary>
    public ScenarioLab(Application application)
    {
        ArgumentNullException.ThrowIfNull(application);
        Application = application;
    }

    /// <summary>The base application scenarios are derived from.</summary>
    public Application Application { get; }

    /// <summary>Starts a new scenario builder with the given name.</summary>
    public Scenario Scenario(string name) => new(this, name);

    /// <summary>Creates, configures and runs a scenario in one call.</summary>
    public Task<ScenarioResult> RunAsync(
        string name,
        Action<Scenario> configure,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(configure);
        var scenario = Scenario(name);
        configure(scenario);
        return scenario.RunAsync(cancellationToken);
    }

    /// <summary>Synchronously creates, configures and runs a scenario in one call.</summary>
    public ScenarioResult Run(string name, Action<Scenario> configure) =>
        RunAsync(name, configure).GetAwaiter().GetResult();

    /// <summary>Builds a rerunnable <see cref="TraceScenario"/> from a trace, bound to this lab.</summary>
    public TraceScenario FromTrace(RunTrace trace, object? seed = null) =>
        TraceScenario.FromTrace(trace, seed) with { Lab = this };
}
