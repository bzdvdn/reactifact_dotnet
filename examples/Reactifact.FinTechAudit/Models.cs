namespace Reactifact.FinTechAuditExample;

/// <summary>Finance audit question.</summary>
public sealed record Question(string Text);

/// <summary>Materialized CSV table preserving schema and rows.</summary>
public sealed record Table(IReadOnlyList<string> Columns, IReadOnlyList<IReadOnlyList<string>> Rows, string Locator);

/// <summary>Materialized policy document.</summary>
public sealed record Policy(string Text, string Locator);

/// <summary>Deterministic cloud spend total by month.</summary>
public sealed record Spend(string Category, double Total, IReadOnlyDictionary<string, double> ByMonth, string Currency = "USD");

/// <summary>Variance of actual vs budget and policy verdict.</summary>
public sealed record Variance(string Category, double Actual, double Budget, double Pct, double Threshold, bool WithinPolicy);

/// <summary>Prose answer with exact figures and citations.</summary>
public sealed record AuditAnswer(string Text, IReadOnlyDictionary<string, double> Figures, IReadOnlyList<string> Citations);
