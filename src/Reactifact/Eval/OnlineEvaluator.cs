using Microsoft.Extensions.Logging;

namespace Reactifact;

/// <summary>Samples live runs from a trace store, scores them and tags passes/failures.</summary>
public sealed class OnlineEvaluator
{
    private readonly ITraceStore _store;
    private readonly OnlineEvalConfig _config;
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>Creates an online evaluator.</summary>
    public OnlineEvaluator(ITraceStore store, OnlineEvalConfig config, Action<OnlineReport>? onReport = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(config);
        if (config.Evaluators.Count == 0)
        {
            throw new ArgumentException("at least one evaluator is required", nameof(config));
        }
        if (config.Strategy is not ("random" or "head"))
        {
            throw new ArgumentException("strategy must be 'random' or 'head'", nameof(config));
        }
        if (config.Limit < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(config), "limit must be >= 1");
        }
        if (config.SampleRate < 0.0 || config.SampleRate > 1.0 || double.IsNaN(config.SampleRate))
        {
            throw new ArgumentOutOfRangeException(nameof(config), "sampleRate must be in 0..1");
        }
        if (config.PassedThreshold < 0.0 || config.PassedThreshold > 1.0 || double.IsNaN(config.PassedThreshold))
        {
            throw new ArgumentOutOfRangeException(nameof(config), "passedThreshold must be in 0..1");
        }
        _store = store;
        _config = config;
        OnReport = onReport;
    }

    /// <summary>Underlying trace store.</summary>
    public ITraceStore Store => _store;

    /// <summary>Evaluation configuration.</summary>
    public OnlineEvalConfig Config => _config;

    /// <summary>Callback invoked after each batch.</summary>
    public Action<OnlineReport>? OnReport { get; }

    /// <summary>Report of the most recent batch, or null before the first run.</summary>
    public OnlineReport? LastReport { get; private set; }

    /// <summary>Scores one batch of sampled runs (serialized across concurrent calls).</summary>
    public async Task<OnlineReport> RunOnceAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var report = await EvaluateAsync(cancellationToken).ConfigureAwait(false);
            LastReport = report;
            OnReport?.Invoke(report);
            return report;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Repeats batches at an interval; failures are logged and never stop the loop.</summary>
    public async Task RunForeverAsync(
        TimeSpan interval,
        CancellationToken stopToken = default,
        int? maxBatches = null)
    {
        if (interval < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(interval), "interval must be >= 0");
        }
        var batches = 0;
        var logger = ReactifactLog.CreateLogger("Reactifact.Eval.Online");
        while (!stopToken.IsCancellationRequested && (maxBatches is null || batches < maxBatches))
        {
            try
            {
                await RunOnceAsync(stopToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stopToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "online eval batch failed");
            }
            batches++;
            if (maxBatches is { } max && batches >= max)
            {
                return;
            }
            try
            {
                await Task.Delay(interval, stopToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private async Task<OnlineReport> EvaluateAsync(CancellationToken cancellationToken)
    {
        var traces = await _store.ListAsync(cancellationToken).ConfigureAwait(false);
        IEnumerable<RunTrace> matching = traces.Reverse();
        if (!string.IsNullOrWhiteSpace(_config.SessionId))
        {
            matching = matching.Where(trace => string.Equals(trace.SessionId, _config.SessionId, StringComparison.Ordinal));
        }
        if (_config.Outcome is { } outcome)
        {
            matching = matching.Where(trace => trace.Outcome == outcome);
        }
        if (_config.Tags is { Count: > 0 } tags)
        {
            if (_store is ITraceReviewStore review)
            {
                var tagged = new List<RunTrace>();
                foreach (var trace in matching)
                {
                    var assigned = (await review.AnnotationsAsync(trace.Id, cancellationToken).ConfigureAwait(false))
                        .Select(item => item.Tag)
                        .ToHashSet(StringComparer.Ordinal);
                    if (tags.All(assigned.Contains))
                    {
                        tagged.Add(trace);
                    }
                }
                matching = tagged;
            }
            else
            {
                matching = [];
            }
        }
        var candidates = matching.Take(_config.Limit).ToArray();
        var sampled = Sample(candidates);
        var results = new List<OnlineEvalResult>();
        var passIds = new List<string>();
        var failIds = new List<string>();
        var evaluated = 0;
        var skipped = 0;
        var failed = 0;
        foreach (var trace in sampled)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Context? context = null;
            if (_config.ContextProvider is not null || _config.Evaluators.Any(metric => metric.Name.StartsWith("context", StringComparison.Ordinal)))
            {
                context = _config.ContextProvider?.Invoke(trace);
            }
            var outputs = context is not null
                ? OutputsFromContext(context)
                : OutputsFromTrace(trace);
            var references = _config.ReferenceProvider?.Invoke(trace)
                             ?? new Dictionary<string, object?>(StringComparer.Ordinal);
            var input = new OnlineEvalInput
            {
                TraceId = trace.Id,
                Trace = trace,
                Context = context,
                Outputs = outputs,
                ReferenceOutputs = references,
            };
            var metrics = new List<OnlineMetricResult>();
            var skippedNames = new List<string>();
            foreach (var metric in _config.Evaluators)
            {
                double? score;
                try
                {
                    score = await metric.ScoreAsync(input, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception)
                {
                    score = null;
                }
                if (score is null)
                {
                    skippedNames.Add(metric.Name);
                    continue;
                }
                metrics.Add(new OnlineMetricResult(metric.Name,
                    Math.Round(Math.Clamp(score.Value, 0.0, 1.0), 4)));
            }
            results.Add(new OnlineEvalResult
            {
                TraceId = trace.Id,
                Metrics = metrics,
                Skipped = skippedNames,
            });
            if (metrics.Count > 0)
            {
                evaluated++;
                if (new OnlineEvalResult { Metrics = metrics }.Overall >= _config.PassedThreshold)
                {
                    passIds.Add(trace.Id);
                }
                else
                {
                    failIds.Add(trace.Id);
                    failed++;
                }
            }
            else if (skippedNames.Count > 0)
            {
                skipped++;
            }
        }
        var annotated = 0;
        if (_config.Annotate && _store is ITraceReviewStore reviewer)
        {
            if (passIds.Count > 0)
            {
                annotated += await reviewer.TagRunsAsync(
                    passIds, _config.Tag, note: "online eval passed",
                    cancellationToken: cancellationToken).ConfigureAwait(false);
            }
            if (failIds.Count > 0)
            {
                annotated += await reviewer.TagRunsAsync(
                    failIds, _config.FailureTag, note: $"online eval < {_config.PassedThreshold}",
                    cancellationToken: cancellationToken).ConfigureAwait(false);
            }
        }
        return new OnlineReport
        {
            Results = results,
            Sampled = sampled.Length,
            Evaluated = evaluated,
            Skipped = skipped,
            Annotated = annotated,
            Failed = failed,
        };
    }

    private RunTrace[] Sample(RunTrace[] candidates)
    {
        if (_config.Strategy == "head" || _config.SampleRate >= 1.0)
        {
            return candidates;
        }
        var random = new Random(_config.Seed);
        return candidates.Where(_ => random.NextDouble() < _config.SampleRate).ToArray();
    }

    private static Dictionary<string, object?> OutputsFromTrace(RunTrace trace)
    {
        var writes = trace.Spans.SelectMany(span => span.WriteRefs).ToArray();
        var answers = writes.Where(reference => ShortType(reference.Type) == "Answer").ToArray();
        if (answers.Length > 0)
        {
            return new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["answer"] = answers[^1].Data ?? "",
            };
        }
        var byType = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var reference in writes)
        {
            var key = ShortType(reference.Type) is { Length: > 0 } type ? type : "artifact";
            if (!byType.TryGetValue(key, out var values))
            {
                values = [];
                byType[key] = values;
            }
            values.Add(reference.Data ?? "");
        }
        return new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["artifacts"] = byType,
        };
    }

    private static Dictionary<string, object?> OutputsFromContext(Context context)
    {
        var artifacts = context.ListAll().ToArray();
        var answers = artifacts.Where(artifact => artifact.DataType.Name == "Answer").ToArray();
        if (answers.Length > 0)
        {
            var data = answers[^1].Data;
            var outputs = new Dictionary<string, object?>(StringComparer.Ordinal);
            var textProperty = data?.GetType().GetProperty("Text");
            object answerValue = textProperty?.GetValue(data) is string text
                ? text
                : System.Text.Json.JsonSerializer.SerializeToElement(data, data?.GetType() ?? typeof(object), JsonDefaults.Options);
            outputs["answer"] = answerValue;
            var sourcesProperty = data?.GetType().GetProperty("Sources");
            if (sourcesProperty?.GetValue(data) is System.Collections.IEnumerable sources and not string)
            {
                outputs["sources"] = sources.Cast<object?>().ToArray();
            }
            return outputs;
        }
        var byType = artifacts.GroupBy(artifact => artifact.DataType.Name, StringComparer.Ordinal)
            .ToDictionary(group => group.Key,
                group => group.Select(artifact => System.Text.Json.JsonSerializer.SerializeToElement(
                    artifact.Data, artifact.DataType, JsonDefaults.Options)).ToArray(),
                StringComparer.Ordinal);
        return new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["artifacts"] = byType,
        };
    }

    private static string ShortType(string type)
    {
        var index = type.LastIndexOf('.');
        return index >= 0 ? type[(index + 1)..] : type;
    }
}
