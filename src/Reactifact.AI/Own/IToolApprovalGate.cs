namespace Reactifact.AI;

/// <summary>Approval gate consulted by <see cref="ToolLoop"/> before running destructive/approval-required tools.</summary>
public interface IToolApprovalGate
{
    /// <summary>Decides whether the tool call may execute now.</summary>
    ValueTask<ToolApprovalOutcome> DecideAsync(LLMTool tool, LLMToolCall call, CancellationToken cancellationToken);
}
