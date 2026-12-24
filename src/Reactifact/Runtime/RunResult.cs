namespace Reactifact;

/// <summary>Outcome of one run: final context, stats and reproducible hash.</summary>
public sealed class RunResult
{
    internal RunResult(Context context, RunStats stats)
    {
        Context = context;
        Outcome = stats.Outcome;
        Runs = stats.Runs;
        Iterations = stats.Iterations;
        Errors = stats.Errors;
        Duration = stats.Duration;
        PromptTokens = stats.PromptTokens;
        CompletionTokens = stats.CompletionTokens;
        Cost = stats.Cost;
        Trace = stats.Trace;
    }

    /// <summary>The final context state.</summary>
    public Context Context { get; }

    /// <summary>Why the run stopped.</summary>
    public RunOutcome Outcome { get; }

    /// <summary>Number of node executions performed.</summary>
    public int Runs { get; }

    /// <summary>Number of generations executed.</summary>
    public int Iterations { get; }

    /// <summary>Number of isolated node failures.</summary>
    public int Errors { get; }

    /// <summary>Wall-clock duration of the run.</summary>
    public TimeSpan Duration { get; }

    /// <summary>Prompt tokens accounted during the turn.</summary>
    public long PromptTokens { get; }

    /// <summary>Completion tokens accounted during the turn.</summary>
    public long CompletionTokens { get; }

    /// <summary>Total prompt + completion tokens accounted during the turn.</summary>
    public long TotalTokens => PromptTokens + CompletionTokens;

    /// <summary>Cost accounted during the turn through the configured <see cref="Pricer"/>.</summary>
    public double Cost { get; }

    /// <summary>In-memory trace when <see cref="RunConfig.Traces"/> is enabled; otherwise null.</summary>
    public RunTrace? Trace { get; }

    /// <summary>Reproducible fingerprint of the final context state.</summary>
    public string Hash => ContextHashing.ContextHash(Context);

    /// <summary>Returns the latest artifact of <typeparamref name="T"/>, or null.</summary>
    public Artifact<T>? Latest<T>() => Context.Latest<T>();

    /// <summary>Returns the latest artifact of <typeparamref name="T"/>, or throws when absent.</summary>
    public Artifact<T> Require<T>() =>
        Context.Latest<T>() ?? throw new InvalidOperationException(
            $"no {typeof(T).Name} artifact was produced (outcome: {Outcome})");
}
