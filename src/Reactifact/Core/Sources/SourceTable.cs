namespace Reactifact;

/// <summary>Structured tabular payload returned when resolving a CSV/table source.</summary>
/// <param name="Columns">Column headers.</param>
/// <param name="Rows">Data rows.</param>
public sealed record SourceTable(IReadOnlyList<string> Columns, IReadOnlyList<IReadOnlyList<string>> Rows);
