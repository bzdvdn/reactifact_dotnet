namespace Reactifact.AI;

/// <summary>State of one video generation task.</summary>
public sealed record VideoResult
{
    /// <summary>Remote task id.</summary>
    public string Id { get; init; } = "";
    /// <summary>Normalized status: pending, processing, completed or failed.</summary>
    public string Status { get; init; } = "pending";
    /// <summary>Download URL when completed.</summary>
    public string? Url { get; init; }
    /// <summary>Error text when failed.</summary>
    public string? Error { get; init; }
    /// <summary>Embedded video bytes, when supplied without a URL.</summary>
    public byte[]? Data { get; init; }
    /// <summary>Raw provider response data.</summary>
    public IReadOnlyDictionary<string, object?> Extra { get; init; } = new Dictionary<string, object?>();
}
