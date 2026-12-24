namespace Reactifact;

/// <summary>Plan artifact describing the task ids of one map-reduce key.</summary>
/// <param name="Key">Plan namespace key.</param>
/// <param name="Total">Number of tasks to map.</param>
/// <param name="TaskIds">Stable task artifact ids in index order.</param>
public sealed record MapPlan(
    string Key,
    int Total,
    IReadOnlyList<string> TaskIds);
