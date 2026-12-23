namespace Reactifact;

/// <summary>A tool call requested by an assistant response in an LLM trace span.</summary>
/// <param name="Id">Provider call id.</param>
/// <param name="Name">Tool name.</param>
/// <param name="ArgumentsJson">Raw JSON arguments.</param>
public sealed record LlmToolCallTrace(string Id, string Name, string ArgumentsJson);
