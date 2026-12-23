namespace Reactifact.AI;

/// <summary>
/// Approval gate for tools marked <see cref="ToolAttribute.RequiresApproval"/>
/// or <see cref="ToolAttribute.Destructive"/>. Return false to reject a call
/// (the catalog throws <see cref="ToolApprovalDeniedException"/> instead of
/// invoking the tool).
/// </summary>
public interface IToolApprovalPolicy
{
    /// <summary>Decides whether the tool call may proceed.</summary>
    /// <param name="tool">Tool being invoked.</param>
    /// <param name="arguments">Arguments supplied by the model.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    ValueTask<bool> ApproveAsync(
        AgentTool tool,
        IReadOnlyDictionary<string, object?> arguments,
        CancellationToken cancellationToken);
}
