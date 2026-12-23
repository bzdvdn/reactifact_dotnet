namespace Reactifact.Knowledge;

/// <summary>One job row in a knowledge job ledger.</summary>
public sealed record JobRecord
{
    /// <summary>Unique job id.</summary>
    public string Id { get; init; } = "";
    /// <summary>Source id being ingested.</summary>
    public string SourceId { get; init; } = "";
    /// <summary>Current lifecycle status.</summary>
    public JobStatus Status { get; init; }
    /// <summary>Number of claims/attempts.</summary>
    public int Attempt { get; init; }
    /// <summary>When the job was enqueued.</summary>
    public DateTimeOffset? EnqueuedAt { get; init; }
    /// <summary>When the job was first claimed.</summary>
    public DateTimeOffset? StartedAt { get; init; }
    /// <summary>When the job finished.</summary>
    public DateTimeOffset? FinishedAt { get; init; }
    /// <summary>Last worker heartbeat.</summary>
    public DateTimeOffset? HeartbeatAt { get; init; }
    /// <summary>Worker name that claimed the job.</summary>
    public string Worker { get; init; } = "";
    /// <summary>Set when an operator requested cancellation.</summary>
    public bool CancelRequested { get; init; }
    /// <summary>Failure or cancellation message.</summary>
    public string? Error { get; init; }
    /// <summary>Failure classification (<c>transient</c> or <c>permanent</c>).</summary>
    public string? ErrorKind { get; init; }
    /// <summary>Serialized ingest report statistics.</summary>
    public IReadOnlyDictionary<string, object?> Stats { get; init; } = new Dictionary<string, object?>();

    /// <summary>Converts the record into a JSON-friendly dictionary using snake_case keys.</summary>
    public Dictionary<string, object?> ToDictionary() => new()
    {
        ["id"] = Id,
        ["source_id"] = SourceId,
        ["status"] = Status.ToWireValue(),
        ["attempt"] = Attempt,
        ["enqueued_at"] = EnqueuedAt?.ToString("O"),
        ["started_at"] = StartedAt?.ToString("O"),
        ["finished_at"] = FinishedAt?.ToString("O"),
        ["heartbeat_at"] = HeartbeatAt?.ToString("O"),
        ["worker"] = Worker,
        ["cancel_requested"] = CancelRequested,
        ["error"] = Error,
        ["error_kind"] = ErrorKind,
        ["stats"] = Stats,
    };
}
