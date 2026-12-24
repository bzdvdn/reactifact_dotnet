namespace Reactifact;

/// <summary>One item fanned out to the map phase of a map-reduce run.</summary>
/// <param name="Key">Plan namespace key.</param>
/// <param name="Index">Zero-based item index.</param>
/// <param name="Payload">JSON-safe item payload.</param>
public sealed record MapTask(
    string Key,
    int Index,
    IReadOnlyDictionary<string, object?> Payload);
