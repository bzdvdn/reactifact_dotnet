namespace Reactifact;

/// <summary>One map task output or collected failure.</summary>
/// <param name="Key">Plan namespace key.</param>
/// <param name="Index">Zero-based item index.</param>
/// <param name="Payload">JSON-safe mapped payload; empty on failure.</param>
/// <param name="Error">Collected failure text, or null on success.</param>
public sealed record MapResult(
    string Key,
    int Index,
    IReadOnlyDictionary<string, object?> Payload,
    string? Error = null);
