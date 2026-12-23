namespace Reactifact;

/// <summary>Deterministic precision, recall and F1 for citation sets.</summary>
/// <param name="Precision">Fraction of actual citations that were expected.</param>
/// <param name="Recall">Fraction of expected citations that were found.</param>
/// <param name="F1">Harmonic mean of precision and recall.</param>
/// <param name="Missing">Expected citations not present in the actual set, ordinal-sorted.</param>
/// <param name="Extra">Actual citations not expected, ordinal-sorted.</param>
public sealed record CitationScore(
    double Precision,
    double Recall,
    double F1,
    IReadOnlyList<string> Missing,
    IReadOnlyList<string> Extra);
