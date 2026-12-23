namespace Reactifact;

/// <summary>One difference found between two JSON documents.</summary>
/// <param name="Path">JSON path, for example <c>$.items[1].name</c>.</param>
/// <param name="Kind">Difference kind: <c>changed</c>, <c>missing</c> or <c>unexpected</c>.</param>
/// <param name="Expected">Expected value rendered as JSON, when present.</param>
/// <param name="Actual">Actual value rendered as JSON, when present.</param>
public sealed record JsonDifference(string Path, string Kind, string? Expected, string? Actual);
