namespace Reactifact;

/// <summary>Runs an <see cref="EvalDataset{TInput, TExpected}"/> through <see cref="ScenarioLab"/> cases.</summary>
public sealed class EvalRunner
{
    /// <summary>Creates a runner over a scenario lab.</summary>
    public EvalRunner(ScenarioLab lab)
    {
        ArgumentNullException.ThrowIfNull(lab);
        Lab = lab;
    }

    /// <summary>The scenario lab used to run cases.</summary>
    public ScenarioLab Lab { get; }

    /// <summary>
    /// Runs every dataset case as a scenario named <c>{dataset}/{caseId}</c>,
    /// extracts the actual value, applies the metric and aggregates results.
    /// Scenario or extraction errors are captured per case, not thrown.
    /// </summary>
    public async Task<EvalReport> RunAsync<TInput, TExpected>(
        EvalDataset<TInput, TExpected> dataset,
        Action<Scenario, TInput> configure,
        Func<ScenarioResult, TExpected> actual,
        Func<TExpected, TExpected, MetricResult> metric,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(dataset);
        ArgumentNullException.ThrowIfNull(configure);
        ArgumentNullException.ThrowIfNull(actual);
        ArgumentNullException.ThrowIfNull(metric);
        var results = new List<EvalCaseResult>(dataset.Cases.Count);
        foreach (var evalCase in dataset.Cases)
        {
            try
            {
                var scenario = Lab.Scenario(dataset.Name + "/" + evalCase.Id);
                configure(scenario, evalCase.Input);
                var result = await scenario.RunAsync(cancellationToken).ConfigureAwait(false);
                var actualValue = actual(result);
                var metricResult = metric(actualValue, evalCase.Expected);
                results.Add(new EvalCaseResult
                {
                    CaseId = evalCase.Id,
                    Passed = metricResult.Passed,
                    Metric = metricResult,
                    Hash = result.Hash,
                    Result = result,
                });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                results.Add(new EvalCaseResult
                {
                    CaseId = evalCase.Id,
                    Passed = false,
                    Error = ex.Message,
                });
            }
        }
        return new EvalReport(dataset.Name, results);
    }

    /// <summary>Synchronously runs every dataset case.</summary>
    public EvalReport Run<TInput, TExpected>(
        EvalDataset<TInput, TExpected> dataset,
        Action<Scenario, TInput> configure,
        Func<ScenarioResult, TExpected> actual,
        Func<TExpected, TExpected, MetricResult> metric) =>
        RunAsync(dataset, configure, actual, metric).GetAwaiter().GetResult();
}
