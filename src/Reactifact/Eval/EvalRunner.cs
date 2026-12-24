namespace Reactifact;

/// <summary>Runs an <see cref="EvalDataset{TInput, TExpected}"/> through <see cref="ScenarioLab"/> cases.</summary>
public sealed class EvalRunner
{
    private readonly ScenarioLab _lab;

    /// <summary>Creates a runner over a scenario lab.</summary>
    public EvalRunner(ScenarioLab lab)
    {
        ArgumentNullException.ThrowIfNull(lab);
        _lab = lab;
    }

    /// <summary>The scenario lab used to run cases.</summary>
    public ScenarioLab Lab => _lab;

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

    /// <summary>
    /// Runs every dataset case with bounded parallelism (at most
    /// <paramref name="maxConcurrency"/> scenarios in flight). Results stay in
    /// dataset order; <paramref name="onResult"/> is invoked as each case
    /// completes (completion order), matching the Python progress hook.
    /// </summary>
    public async Task<EvalReport> RunAsync<TInput, TExpected>(
        EvalDataset<TInput, TExpected> dataset,
        Action<Scenario, TInput> configure,
        Func<ScenarioResult, TExpected> actual,
        Func<TExpected, TExpected, MetricResult> metric,
        int maxConcurrency,
        Action<EvalCaseResult>? onResult = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(dataset);
        ArgumentNullException.ThrowIfNull(configure);
        ArgumentNullException.ThrowIfNull(actual);
        ArgumentNullException.ThrowIfNull(metric);
        if (maxConcurrency < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(maxConcurrency), "maxConcurrency must be >= 1");
        }
        if (maxConcurrency == 1)
        {
            var sequential = new List<EvalCaseResult>(dataset.Cases.Count);
            foreach (var evalCase in dataset.Cases)
            {
                var result = await RunCaseAsync(dataset.Name, evalCase, configure, actual, metric, cancellationToken)
                    .ConfigureAwait(false);
                sequential.Add(result);
                onResult?.Invoke(result);
            }
            return new EvalReport(dataset.Name, sequential);
        }
        using var gate = new SemaphoreSlim(maxConcurrency, maxConcurrency);
        var results = new EvalCaseResult?[dataset.Cases.Count];
        var tasks = dataset.Cases.Select(async (evalCase, index) =>
        {
            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var result = await RunCaseAsync(dataset.Name, evalCase, configure, actual, metric, cancellationToken)
                    .ConfigureAwait(false);
                results[index] = result;
                onResult?.Invoke(result);
            }
            finally
            {
                gate.Release();
            }
        }).ToArray();
        await Task.WhenAll(tasks).ConfigureAwait(false);
        return new EvalReport(dataset.Name, results.Select(result => result!).ToArray());
    }

    private async Task<EvalCaseResult> RunCaseAsync<TInput, TExpected>(
        string datasetName,
        EvalCase<TInput, TExpected> evalCase,
        Action<Scenario, TInput> configure,
        Func<ScenarioResult, TExpected> actual,
        Func<TExpected, TExpected, MetricResult> metric,
        CancellationToken cancellationToken)
    {
        try
        {
            var scenario = _lab.Scenario(datasetName + "/" + evalCase.Id);
            configure(scenario, evalCase.Input);
            var result = await scenario.RunAsync(cancellationToken).ConfigureAwait(false);
            var actualValue = actual(result);
            var metricResult = metric(actualValue, evalCase.Expected);
            return new EvalCaseResult
            {
                CaseId = evalCase.Id,
                Passed = metricResult.Passed,
                Metric = metricResult,
                Hash = result.Hash,
                Result = result,
            };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new EvalCaseResult
            {
                CaseId = evalCase.Id,
                Passed = false,
                Error = ex.Message,
            };
        }
    }

    /// <summary>Synchronously runs every dataset case.</summary>
    public EvalReport Run<TInput, TExpected>(
        EvalDataset<TInput, TExpected> dataset,
        Action<Scenario, TInput> configure,
        Func<ScenarioResult, TExpected> actual,
        Func<TExpected, TExpected, MetricResult> metric) =>
        RunAsync(dataset, configure, actual, metric).GetAwaiter().GetResult();
}
