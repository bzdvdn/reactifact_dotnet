namespace Reactifact.AI;

/// <summary>A tool call requested by the model.</summary>
/// <param name="Id">Provider call id, echoed back in the tool result.</param>
/// <param name="Name">Requested tool name.</param>
/// <param name="ArgumentsJson">Raw JSON object with tool arguments.</param>
public sealed record LLMToolCall(string Id, string Name, string ArgumentsJson);
