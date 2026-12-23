namespace Reactifact;

/// <summary>One retrieval query plus relevant identifiers (binary or graded gains).</summary>
/// <param name="Query">Query text.</param>
/// <param name="Relevant">Relevant ids with gains (1.0 for binary relevance).</param>
/// <param name="Name">Optional case name (defaults to the query).</param>
public sealed record RetrievalCase(
    string Query,
    IReadOnlyDictionary<string, double> Relevant,
    string Name = "")
{
    /// <summary>Creates a binary-relevance case from a list of relevant ids.</summary>
    public RetrievalCase(string query, IEnumerable<string> relevant, string name = "")
        : this(query, relevant.ToDictionary(id => id, _ => 1.0, StringComparer.Ordinal), name)
    {
    }

    /// <summary>Normalized gains map.</summary>
    public IReadOnlyDictionary<string, double> Gains() => Relevant;
}
