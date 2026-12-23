namespace Reactifact;

/// <summary>Live progress notification reported through <see cref="RunConfig.Progress"/>.</summary>
public sealed record ProgressEvent
{
    /// <summary>Kind of progress event.</summary>
    public ProgressKind Kind { get; init; }

    /// <summary>Flow name.</summary>
    public string Flow { get; init; } = "";

    /// <summary>Generation number in the turn, or 0 for run-level events.</summary>
    public int Generation { get; init; }

    /// <summary>Node name for node-level events.</summary>
    public string? Node { get; init; }

    /// <summary>Stage name for node-level events, or null for a flat node.</summary>
    public string? Stage { get; init; }

    /// <summary>Whether a node execution succeeded, for node completion events.</summary>
    public bool? Succeeded { get; init; }

    /// <summary>Whether a node produced an effective committed patch.</summary>
    public bool? Committed { get; init; }

    /// <summary>Error message when a node failed.</summary>
    public string? Error { get; init; }

    /// <summary>Final context hash for run completion events.</summary>
    public string? Hash { get; init; }

    /// <summary>Optional human-readable summary of the event.</summary>
    public string? Message { get; init; }

    /// <summary>Optional structured details (tool name, group, model, counts, ...).</summary>
    public IReadOnlyDictionary<string, object?>? Data { get; init; }

    /// <summary>Wall-clock time when the event was created.</summary>
    public DateTimeOffset Timestamp { get; init; }
}
