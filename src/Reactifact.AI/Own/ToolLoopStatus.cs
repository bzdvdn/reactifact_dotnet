namespace Reactifact.AI;

/// <summary>Outcome of one <see cref="ToolLoop"/> pass.</summary>
public enum ToolLoopStatus
{
    /// <summary>The model produced a final answer without further tool calls.</summary>
    Completed,

    /// <summary>A tool needs approval; resume with <see cref="ToolLoop.ResumeAsync"/>.</summary>
    WaitingForApproval,

    /// <summary>The maximum number of model calls was reached.</summary>
    MaxIterationsExceeded,

    /// <summary>The maximum number of tool executions was reached.</summary>
    MaxToolCallsExceeded,
}
