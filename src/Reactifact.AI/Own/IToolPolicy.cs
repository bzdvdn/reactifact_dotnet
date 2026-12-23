namespace Reactifact.AI;

/// <summary>Declarative policy deciding whether a tool call may execute.</summary>
public interface IToolPolicy
{
    /// <summary>Evaluates one tool call.</summary>
    ValueTask<ToolPolicyDecision> EvaluateAsync(
        LLMTool tool,
        LLMToolCall call,
        CancellationToken cancellationToken = default);
}
