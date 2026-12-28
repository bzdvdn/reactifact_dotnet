namespace Reactifact;

/// <summary>Trace record of one node execution inside a generation.</summary>
public sealed record NodeSpan
{
    /// <summary>Generation number in the turn, starting at 1.</summary>
    public int Generation { get; init; }

    /// <summary>Index of the work item inside the generation.</summary>
    public int Index { get; init; }

    /// <summary>Node name.</summary>
    public string Node { get; init; } = "";

    /// <summary>Stage name, or null for a flat node.</summary>
    public string? Stage { get; init; }

    /// <summary>Node priority.</summary>
    public int Priority { get; init; }

    /// <summary>The event that matched the node run.</summary>
    public TraceEvent? Trigger { get; init; }

    /// <summary>Stable type id of the artifact that triggered this span.</summary>
    public string? EventArtifactType { get; init; }

    /// <summary>Id of the artifact that triggered this span.</summary>
    public string? EventArtifactId { get; init; }

    /// <summary>Declared node contract captured for the dashboard.</summary>
    public NodeContractTrace? Contract { get; init; }

    /// <summary>Artifacts read by the node, resolved from the generation snapshot.</summary>
    public IReadOnlyList<ArtifactRef> Reads { get; init; } = [];

    /// <summary>Knowledge operations (embedding/index/retrieval) executed inside this span.</summary>
    public IReadOnlyList<TraceOperation> Operations { get; init; } = [];

    /// <summary>Artifact ids created, updated or deleted by the committed patch.</summary>
    public IReadOnlyList<string> Writes { get; init; } = [];

    /// <summary>Artifact references created, updated or deleted by the committed patch.</summary>
    public IReadOnlyList<ArtifactRef> WriteRefs { get; init; } = [];

    /// <summary>Provenance relations linked or unlinked by this span.</summary>
    public IReadOnlyList<TraceRelation> Relations { get; init; } = [];

    /// <summary>True when the node produced an effective, committed patch.</summary>
    public bool Committed { get; init; }

    /// <summary>True when the node completed without an error.</summary>
    public bool Succeeded { get; init; }

    /// <summary>True when the failure was isolated by <see cref="RunConfig.IsolateErrors"/>.</summary>
    public bool Isolated { get; init; }

    /// <summary>Error message when the node failed.</summary>
    public string? Error { get; init; }

    /// <summary>Returned output kind name, for example Create, Update or None.</summary>
    public string? OutputKind { get; init; }

    /// <summary>Wall-clock start time of the node execution.</summary>
    public DateTimeOffset StartedAt { get; init; }

    /// <summary>Wall-clock duration of the node execution in milliseconds.</summary>
    public double DurationMs { get; init; }
}
