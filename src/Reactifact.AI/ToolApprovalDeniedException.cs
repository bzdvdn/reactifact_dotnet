namespace Reactifact.AI;

/// <summary>Thrown when an approval policy rejects a tool call.</summary>
/// <param name="toolName">Name of the rejected tool.</param>
public sealed class ToolApprovalDeniedException(string toolName)
    : Exception($"tool '{toolName}' was not approved")
{
    /// <summary>Name of the rejected tool.</summary>
    public string ToolName { get; } = toolName;
}
