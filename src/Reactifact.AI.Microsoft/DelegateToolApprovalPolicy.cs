namespace Reactifact.AI;

/// <summary>Approval policy backed by a synchronous callback (for example a UI confirmation).</summary>
/// <param name="approve">Callback returning true to allow the tool call.</param>
public sealed class DelegateToolApprovalPolicy(
    Func<AgentTool, IReadOnlyDictionary<string, object?>, bool> approve) : IToolApprovalPolicy
{
    /// <summary>Decides whether the tool call may proceed.</summary>
    public ValueTask<bool> ApproveAsync(
        AgentTool tool,
        IReadOnlyDictionary<string, object?> arguments,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(tool);
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(approve(tool, arguments));
    }
}
