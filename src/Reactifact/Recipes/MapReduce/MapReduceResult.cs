namespace Reactifact;

/// <summary>Result of one map-reduce run: child context, artifacts and run metadata.</summary>
public sealed class MapReduceResult
{
    /// <summary>Isolated child context holding plan, tasks, results and reduced artifact.</summary>
    public required Context Context { get; init; }

    /// <summary>Plan artifact (<c>map-plan:{key}</c>).</summary>
    public required Artifact<MapPlan> Plan { get; init; }

    /// <summary>Map results sorted by index.</summary>
    public IReadOnlyList<Artifact<MapResult>> Results { get; init; } = [];

    /// <summary>Collected failures in index order.</summary>
    public IReadOnlyList<Artifact<MapResult>> Failures { get; init; } = [];

    /// <summary>Reduced artifact (<c>map-reduced:{key}</c>), when produced.</summary>
    public Artifact<MapReduced>? Reduced { get; init; }

    /// <summary>Underlying child run, when the map flow executed.</summary>
    public RunResult? Run { get; init; }

    /// <summary>Trace/run id of the child run, or empty when no work ran.</summary>
    public string RunId => Run?.Trace?.Id ?? "";

    /// <summary>Parent run id when observed, or empty.</summary>
    public string ParentRunId { get; init; } = "";
}
