namespace Reactifact.AI;

/// <summary>Final typed result produced by the HITL-capable tool-agent flow recipe.</summary>
/// <param name="Status">How the underlying <see cref="ToolLoop"/> stopped.</param>
/// <param name="Text">Final assistant text, or empty when no assistant text was produced.</param>
/// <param name="Messages">Full transcript accumulated by the loop.</param>
/// <param name="Iterations">Number of model calls performed.</param>
/// <param name="ToolCallsExecuted">Number of tool executions performed.</param>
public sealed record ToolAgentReply(
    ToolLoopStatus Status,
    string Text,
    IReadOnlyList<LLMMessage> Messages,
    int Iterations,
    int ToolCallsExecuted);
