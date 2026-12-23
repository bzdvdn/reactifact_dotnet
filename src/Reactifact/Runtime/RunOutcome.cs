namespace Reactifact;

/// <summary>Deterministic outcome of one runtime turn.</summary>
public enum RunOutcome
{
    /// <summary>The context became quiescent.</summary>
    Completed,

    /// <summary>The generation limit was reached while work remained.</summary>
    IterationsExhausted,

    /// <summary>The run budget was reached while events remained.</summary>
    BudgetRunsExceeded,

    /// <summary>The wall-clock deadline cancelled the turn.</summary>
    BudgetTimeExceeded,
}
