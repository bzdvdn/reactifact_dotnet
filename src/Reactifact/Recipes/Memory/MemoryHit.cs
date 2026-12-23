namespace Reactifact;

/// <summary>A ranked long-term-memory search hit.</summary>
/// <param name="Record">Matched record.</param>
/// <param name="Score">Keyword relevance score.</param>
public sealed record MemoryHit(MemoryRecord Record, double Score);
