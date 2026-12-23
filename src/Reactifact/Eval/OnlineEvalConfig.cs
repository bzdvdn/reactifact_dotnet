namespace Reactifact;

/// <summary>Sampling and scoring configuration for online trace evaluation.</summary>
public sealed record OnlineEvalConfig
{
    /// <summary>Named evaluators to apply to each sampled run.</summary>
    public IReadOnlyList<OnlineEvalMetric> Evaluators { get; init; } = [];
    /// <summary>Fraction of matching runs to sample in the <c>random</c> strategy.</summary>
    public double SampleRate { get; init; } = 0.1;
    /// <summary>Sampling strategy: <c>random</c> or <c>head</c>.</summary>
    public string Strategy { get; init; } = "random";
    /// <summary>Seed for deterministic sampling.</summary>
    public int Seed { get; init; }
    /// <summary>Maximum number of newest matching runs considered.</summary>
    public int Limit { get; init; } = 100;
    /// <summary>Optional session id filter.</summary>
    public string? SessionId { get; init; }
    /// <summary>Optional run outcome filter.</summary>
    public RunOutcome? Outcome { get; init; }
    /// <summary>Optional required tag filter.</summary>
    public IReadOnlyList<string>? Tags { get; init; }
    /// <summary>Optional context provider for full-text scoring.</summary>
    public Func<RunTrace, Context?>? ContextProvider { get; init; }
    /// <summary>Optional ground-truth provider per run.</summary>
    public Func<RunTrace, IReadOnlyDictionary<string, object?>?>? ReferenceProvider { get; init; }
    /// <summary>When true, tag passing/failing runs in a review-capable trace store.</summary>
    public bool Annotate { get; init; } = true;
    /// <summary>Tag applied to passing runs.</summary>
    public string Tag { get; init; } = "eval";
    /// <summary>Tag applied to failing runs.</summary>
    public string FailureTag { get; init; } = "eval:failed";
    /// <summary>Minimum per-run average score to pass.</summary>
    public double PassedThreshold { get; init; } = 1.0;
}
