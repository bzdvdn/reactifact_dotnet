using System.Diagnostics;

namespace Reactifact;

/// <summary>Mutable bookkeeping of one runtime turn.</summary>
internal sealed class TurnState
{
    public required Context Context { get; init; }
    public required Budget Budget { get; init; }
    public required int MaxIterations { get; init; }
    public required Stopwatch Clock { get; init; }
    public required CancellationToken Token { get; init; }
    public required bool Isolating { get; init; }
    public required int MaxConcurrency { get; init; }
    public TraceCollector? Trace { get; init; }
    public IProgress<ProgressEvent>? Progress { get; init; }
    public required RuntimeResources Resources { get; init; }
    public IOutboxDispatcher? Dispatcher { get; init; }
    public OutboxRetryPolicy? OutboxRetry { get; init; }
    public Action<Artifact<PendingAction>, Exception>? OnDispatchError { get; init; }

    public int Runs { get; set; }
    public int Iterations { get; set; }
    public int Errors;
    public RunOutcome Outcome { get; set; } = RunOutcome.Completed;

    public bool TimeExceeded =>
        Budget.MaxDuration is { } limit && Clock.Elapsed >= limit;

    public bool BudgetExhausted()
    {
        if (Budget.MaxRuns is { } max && Runs >= max)
        {
            Outcome = RunOutcome.BudgetRunsExceeded;
            return true;
        }
        if (TimeExceeded)
        {
            Outcome = RunOutcome.BudgetTimeExceeded;
            return true;
        }
        return false;
    }

    public RunStats ToStats() => new()
    {
        Runs = Runs,
        Iterations = Iterations,
        Errors = Errors,
        Outcome = Outcome,
        Duration = Clock.Elapsed,
    };
}
