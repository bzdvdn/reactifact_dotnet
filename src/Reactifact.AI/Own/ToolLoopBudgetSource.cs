namespace Reactifact.AI;

/// <summary>Budget limit that stopped a <see cref="ToolLoop"/> run.</summary>
public enum ToolLoopBudgetSource
{
    /// <summary>No budget limit stopped the loop.</summary>
    None,

    /// <summary>The maximum number of tool executions was reached.</summary>
    ToolCalls,

    /// <summary>The time budget was exhausted.</summary>
    Seconds,

    /// <summary>The token budget was exhausted.</summary>
    Tokens,

    /// <summary>The cost budget was exhausted.</summary>
    Cost,
}
