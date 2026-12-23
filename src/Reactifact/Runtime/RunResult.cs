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
