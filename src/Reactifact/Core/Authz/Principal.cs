namespace Reactifact;

/// <summary>Who a run acts for: an id, its capabilities and optional metadata.</summary>
/// <param name="Id">Stable principal id.</param>
/// <param name="Capabilities">Capabilities granted to the principal.</param>
/// <param name="Metadata">Optional JSON-safe metadata.</param>
public sealed record Principal(
    string Id,
    IReadOnlyList<string>? Capabilities = null,
    IReadOnlyDictionary<string, object?>? Metadata = null)
{
    /// <summary>Capabilities granted to the principal.</summary>
    public IReadOnlyList<string> Capabilities { get; init; } = Capabilities ?? [];

    /// <summary>Optional JSON-safe metadata.</summary>
    public IReadOnlyDictionary<string, object?> Metadata { get; init; } =
        Metadata ?? new Dictionary<string, object?>();
}
