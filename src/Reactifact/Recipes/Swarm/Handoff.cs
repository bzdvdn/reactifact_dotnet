namespace Reactifact;

/// <summary>A peer-to-peer handoff artifact naming the next agent and payload.</summary>
public sealed record Handoff
{
    /// <summary>Agent that produced this handoff (stamped by the swarm runner).</summary>
    public string FromAgent { get; init; } = "";

    /// <summary>Target agent name.</summary>
    public required string To { get; init; }

    /// <summary>Short reason for the transfer.</summary>
    public string Reason { get; init; } = "";

    /// <summary>JSON-safe payload forwarded to the target agent.</summary>
    public IReadOnlyDictionary<string, object?> Payload { get; init; } =
        new Dictionary<string, object?>(StringComparer.Ordinal);

    /// <summary>One-based hop number.</summary>
    public int Hop { get; init; }
}
