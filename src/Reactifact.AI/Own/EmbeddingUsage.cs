namespace Reactifact.AI;

/// <summary>Token usage reported by an embedding provider.</summary>
/// <param name="PromptTokens">Input tokens consumed, when reported.</param>
/// <param name="TotalTokens">Total tokens reported, when available.</param>
public sealed record EmbeddingUsage(long? PromptTokens, long? TotalTokens = null);
