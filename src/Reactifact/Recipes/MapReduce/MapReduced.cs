namespace Reactifact;

/// <summary>Reduced payload for a map-reduce key.</summary>
/// <param name="Key">Plan namespace key.</param>
/// <param name="Payload">JSON-safe reduced payload.</param>
/// <param name="Failures">Number of collected map failures.</param>
public sealed record MapReduced(
    string Key,
    IReadOnlyDictionary<string, object?> Payload,
    int Failures = 0);
