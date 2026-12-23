namespace Reactifact.AI;

/// <summary>Human answer to a tool-approval <see cref="PendingQuestion"/>.</summary>
/// <param name="Approved">True when the pending tool call may execute.</param>
/// <param name="Comment">Optional human comment for audit trails.</param>
public sealed record ToolApprovalAnswer(bool Approved, string? Comment = null);
