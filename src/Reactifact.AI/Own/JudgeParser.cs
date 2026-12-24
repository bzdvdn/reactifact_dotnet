namespace Reactifact.AI;

/// <summary>Custom parser converting a judge reply into a normalized <see cref="JudgeResult"/>.</summary>
/// <param name="text">Raw judge reply text.</param>
public delegate JudgeResult JudgeParser(string text);
