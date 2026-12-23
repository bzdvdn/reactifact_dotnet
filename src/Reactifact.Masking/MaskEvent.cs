namespace Reactifact.Masking;

/// <summary>Audit event emitted after a masking call; never contains original values.</summary>
/// <param name="ScopeHash">Short hash of the masking scope.</param>
/// <param name="Counts">Number of masked spans per kind.</param>
/// <param name="UnknownPlaceholders">Placeholders in the reply that were not issued for this call.</param>
/// <param name="RepairedPlaceholders">Placeholders restored despite non-canonical formatting.</param>
public sealed record MaskEvent(
    string ScopeHash,
    IReadOnlyDictionary<string, int> Counts,
    int UnknownPlaceholders = 0,
    int RepairedPlaceholders = 0);
