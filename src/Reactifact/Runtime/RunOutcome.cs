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

    /// <summary>The token budget was exhausted.</summary>
    BudgetTokensExceeded,

    /// <summary>The cost budget was exhausted.</summary>
    BudgetCostExceeded,

    /// <summary>The acting principal's cross-turn quota was exhausted.</summary>
    QuotaExceeded,

    /// <summary>A standalone call failed (for example an MCP tool call trace).</summary>
    Error,
}
