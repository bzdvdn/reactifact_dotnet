namespace Reactifact.AI;

/// <summary>Context handed to an <see cref="LLMTool"/> handler at invocation time.</summary>
/// <param name="Resources">Runtime resources available to the tool.</param>
/// <param name="ToolCallId">Provider call id being executed.</param>
public sealed record ToolInvocationContext(RuntimeResources Resources, string ToolCallId);
