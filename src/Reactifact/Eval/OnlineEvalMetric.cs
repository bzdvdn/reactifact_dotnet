namespace Reactifact;

/// <summary>One named online evaluator returning a score in 0..1, or null to skip.</summary>
public sealed record OnlineEvalMetric
{
    /// <summary>Creates a synchronous online metric.</summary>
    /// <param name="name">Metric name.</param>
    /// <param name="evaluate">Scoring delegate.</param>
    public OnlineEvalMetric(string name, Func<OnlineEvalInput, double?> evaluate)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(evaluate);
        Name = name;
        Evaluate = evaluate;
    }

    /// <summary>Creates an asynchronous online metric (for example an LLM judge).</summary>
    /// <param name="name">Metric name.</param>
    /// <param name="evaluateAsync">Async scoring delegate.</param>
    public OnlineEvalMetric(string name, Func<OnlineEvalInput, CancellationToken, ValueTask<double?>> evaluateAsync)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(evaluateAsync);
        Name = name;
        EvaluateAsync = evaluateAsync;
        Evaluate = _ => throw new InvalidOperationException(
            $"metric '{name}' is asynchronous; use ScoreAsync instead of Evaluate");
    }

    /// <summary>Metric name.</summary>
    public string Name { get; }

    /// <summary>Synchronous scoring delegate; async metrics throw when called directly.</summary>
    public Func<OnlineEvalInput, double?> Evaluate { get; }

    /// <summary>Asynchronous scoring delegate, when this metric is asynchronous.</summary>
    public Func<OnlineEvalInput, CancellationToken, ValueTask<double?>>? EvaluateAsync { get; }

    /// <summary>Invokes the sync or async evaluator delegate.</summary>
    public ValueTask<double?> ScoreAsync(OnlineEvalInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        return EvaluateAsync is not null
            ? EvaluateAsync(input, cancellationToken)
            : ValueTask.FromResult(Evaluate.Invoke(input));
    }
}
