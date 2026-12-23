namespace Reactifact.Knowledge;

/// <summary>Stored fingerprints of one document from the last successful run.</summary>
/// <param name="Content">Content hash.</param>
/// <param name="Listing">Optional listing fingerprint (ETag, blob SHA, ...).</param>
public sealed record DocEntry(string Content, string? Listing = null);
