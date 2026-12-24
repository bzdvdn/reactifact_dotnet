namespace Reactifact;

/// <summary>
/// Scope description passed to a per-run resources factory (reserved for
/// chat/daemon adapters; mirrors the Python <c>ResourceContext</c>).
/// </summary>
public sealed record ResourceContext
{
    /// <summary>Session id when the run belongs to a chat session; empty otherwise.</summary>
    public string SessionId { get; init; } = "";

    /// <summary>Owner/principal id associated with the run, when known.</summary>
    public string OwnerId { get; init; } = "";

    /// <summary>Opaque request metadata associated with the run.</summary>
    public IReadOnlyDictionary<string, object?> Request { get; init; } = new Dictionary<string, object?>();

    /// <summary>Daemon tick number, when the run was triggered by a daemon.</summary>
    public int? Tick { get; init; }
}
