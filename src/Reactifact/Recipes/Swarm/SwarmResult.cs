namespace Reactifact;

/// <summary>
/// Result of a peer handoff chain: shared work context, final artifact,
/// handoffs, child runs and their run ids in hop order.
/// </summary>
public sealed class SwarmResult
{
    /// <summary>Shared work context containing seed, handoffs, final and provenance.</summary>
    public required Context Context { get; init; }

    /// <summary>Final artifact produced by the last agent, or null.</summary>
    public IArtifact? Final { get; init; }

    /// <summary>Handoff artifacts in chain order.</summary>
    public IReadOnlyList<Artifact<Handoff>> Handoffs { get; init; } = [];

    /// <summary>Run ids of each agent hop in order.</summary>
    public IReadOnlyList<string> RunIds { get; init; } = [];

    /// <summary>Child run results in hop order.</summary>
    public IReadOnlyList<RunResult> Runs { get; init; } = [];
}
