namespace Reactifact.AI;

/// <summary>Approval gate backed by a synchronous callback.</summary>
/// <param name="decide">Callback returning the approval outcome.</param>
public sealed class DelegateToolApprovalGate(Func<LLMTool, LLMToolCall, ToolApprovalOutcome> decide) : IToolApprovalGate
{
    /// <inheritdoc />
    public ValueTask<ToolApprovalOutcome> DecideAsync(LLMTool tool, LLMToolCall call, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(tool);
        ArgumentNullException.ThrowIfNull(call);
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(decide(tool, call));
    }
}
