namespace Reactifact;

/// <summary>
/// Runs a peer-to-peer handoff chain: each agent is a normal typed
/// <see cref="Flow"/>; a handoff artifact transfers control to another agent
/// until an agent emits a final artifact (or non-handoff output).
/// </summary>
public static class Swarm
{
    /// <summary>Runs a swarm until a final artifact is produced.</summary>
    /// <param name="parent">Parent context whose resources are reused.</param>
    /// <param name="agents">Named agent flows.</param>
    /// <param name="start">Starting agent name.</param>
    /// <param name="input">Input payload (or <see cref="IArtifact"/> to preserve its id/payload).</param>
    /// <param name="finalType">Optional expected final payload type.</param>
    /// <param name="maxHops">Maximum allowed handoffs.</param>
    /// <param name="allowRepeat">Allow revisiting agents (cycle guard disabled).</param>
    /// <param name="key">Swarm namespace key used in artifact ids.</param>
    /// <param name="name">Run name prefix.</param>
    /// <param name="cancellationToken">Cancellation for all hops.</param>
    public static async Task<SwarmResult> RunAsync(
        Context parent,
        IReadOnlyDictionary<string, Flow> agents,
        string start,
        object input,
        Type? finalType = null,
        int maxHops = 8,
        bool allowRepeat = false,
        string key = "swarm",
        string name = "swarm",
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(parent);
        ArgumentNullException.ThrowIfNull(agents);
        ArgumentNullException.ThrowIfNull(input);
        ArgumentException.ThrowIfNullOrWhiteSpace(start);
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (!agents.ContainsKey(start))
        {
            throw new SwarmError($"unknown start agent '{start}'");
        }
        if (maxHops < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(maxHops), "maxHops must be >= 1");
        }
        var resources = parent.Resources ?? new RuntimeResources();
        var work = new Context(resources);
        IArtifact seed;
        if (input is IArtifact artifact)
        {
            seed = work.Create(artifact.Data, artifact.Id);
        }
        else
        {
            seed = work.Create(input);
        }

        var current = start;
        var currentInput = seed;
        var handoffs = new List<Artifact<Handoff>>();
        var runs = new List<RunResult>();
        var runIds = new List<string>();
        var visited = new List<string> { start };
        while (true)
        {
            if (!agents.TryGetValue(current, out var flow))
            {
                throw new SwarmError($"unknown handoff target '{current}'");
            }
            var childContext = new Context(resources);
            var childSeed = childContext.Create(currentInput.Data, $"seed:{key}:{visited.Count}");
            var childRun = await flow.BuildApplication(new RunConfig { Resources = resources, Traces = true })
                .RunAsync(childContext, cancellationToken: cancellationToken)
                .ConfigureAwait(false);
            runs.Add(childRun);
            runIds.Add(childRun.Trace?.Id ?? "");
            var outputs = childContext.ListAll()
                .Where(candidate => candidate.Id != childSeed.Id)
                .ToArray();
            if (outputs.Length == 0)
            {
                throw new SwarmError($"agent '{current}' produced no output");
            }
            var handoffArtifact = outputs.OfType<IArtifact>()
                .LastOrDefault(candidate => candidate.Data is Handoff);
            if (handoffArtifact is not null)
            {
                var data = (Handoff)handoffArtifact.Data;
                if (visited.Contains(data.To, StringComparer.Ordinal) && !allowRepeat)
                {
                    throw new SwarmCycle($"handoff from '{current}' to '{data.To}' would revisit an agent");
                }
                if (handoffs.Count >= maxHops)
                {
                    throw new SwarmLimit($"swarm reached max_hops={maxHops} at '{current}'");
                }
                var hop = handoffs.Count + 1;
                var updated = data with
                {
                    FromAgent = string.IsNullOrEmpty(data.FromAgent) ? current : data.FromAgent,
                    Hop = hop,
                };
                var recorded = work.Create(updated, $"handoff:{key}:{hop}");
                work.Link(recorded.Id, "handoff_from", currentInput.Id);
                handoffs.Add(recorded);
                visited.Add(updated.To);
                current = updated.To;
                currentInput = recorded;
                continue;
            }
            IArtifact? finalArtifact = null;
            if (finalType is not null)
            {
                finalArtifact = outputs.LastOrDefault(candidate => finalType.IsInstanceOfType(candidate.Data));
                if (finalArtifact is null)
                {
                    throw new SwarmError($"agent '{current}' produced no final {finalType.Name}");
                }
            }
            else
            {
                finalArtifact = outputs[^1];
            }
            var final = work.Create(finalArtifact.Data, $"swarm-final:{key}");
            work.Link(final.Id, "derived_from", currentInput.Id);
            return new SwarmResult
            {
                Context = work,
                Final = final,
                Handoffs = handoffs,
                RunIds = runIds,
                Runs = runs,
            };
        }
    }
}
