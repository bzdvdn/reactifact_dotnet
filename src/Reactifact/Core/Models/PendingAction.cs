namespace Reactifact;

/// <summary>A typed outbox intent; dispatched after commit, once per key.</summary>
public sealed record PendingAction
{
    /// <summary>Idempotency key that makes dispatch safe to retry.</summary>
    public string IdempotencyKey { get; init; } = "";

    /// <summary>Action kind understood by the dispatcher.</summary>
    public string Kind { get; init; } = "";

    /// <summary>Typed action payload.</summary>
    public object? Payload { get; init; }

    /// <summary>Stable type id of <see cref="Payload"/> so snapshots can restore the typed payload.</summary>
    public string? PayloadType { get; init; }

    /// <summary>Dispatch status.</summary>
    public ActionStatus Status { get; init; } = ActionStatus.Pending;

    /// <summary>Number of dispatch attempts made so far.</summary>
    public int Attempts { get; init; }

    /// <summary>Last dispatch error message, when the action failed.</summary>
    public string? Error { get; init; }
}
