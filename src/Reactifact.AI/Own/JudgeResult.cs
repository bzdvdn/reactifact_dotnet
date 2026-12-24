namespace Reactifact.AI;

/// <summary>Parsed verdict from an LLM judge: a score in 0..1 and an optional one-sentence comment.</summary>
/// <param name="Score">Normalized score in 0..1.</param>
/// <param name="Comment">Judge's short explanation.</param>
public sealed record JudgeResult(double Score, string Comment = "");
