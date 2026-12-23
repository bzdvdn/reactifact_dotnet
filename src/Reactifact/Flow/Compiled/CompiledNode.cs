namespace Reactifact;

/// <summary>Compiled node with input resolution and event matching helpers.</summary>
internal sealed class CompiledNode(NodeSpec spec)
{
    public NodeSpec Spec { get; } = spec;
    public string Name => Spec.Name;
    public int Priority => Spec.Priority;
    public IReadOnlyList<KeyValuePair<string, Port>> Bindings => Spec.Bindings;
    public string? Provenance => Spec.Provenance;
    public Type OutputType => Spec.OutputType;
    public FlowStage? Stage => Spec.Stage;

    public bool MatchesEvent(ArtifactEvent evt, IReadOnlyContext context) =>
        Bindings.Any(b => b.Value.IsTrigger && b.Value.MatchesEvent(evt, context));

    public bool IsMatchDebounced(ArtifactEvent evt, IReadOnlyContext context)
    {
        var matching = Bindings.Where(b => b.Value.IsTrigger && b.Value.MatchesEvent(evt, context)).ToList();
        return matching.Count > 0 && matching.All(b => b.Value.IsDebounced);
    }

    public ResolvedInputs Resolve(IReadOnlyContext context, ArtifactEvent? trigger)
    {
        var map = new Dictionary<string, List<IArtifact>>(StringComparer.Ordinal);
        foreach (var binding in Bindings)
        {
            map[binding.Key] = ResolvePort(context, binding.Value, trigger);
        }
        return new ResolvedInputs(map);
    }

    public bool GatePasses(ResolvedInputs inputs) =>
        Bindings.All(b => b.Value.IsOptional || inputs.All(b.Key).Count > 0);

    private static List<IArtifact> ResolvePort(IReadOnlyContext context, Port port, ArtifactEvent? trigger)
    {
        var result = new List<IArtifact>();
        var state = port.State;

        if (state.AnyOfPorts is not null)
        {
            var fromTrigger = trigger is not null && port.IsTrigger && port.MatchesEvent(trigger, context);
            foreach (var sub in state.AnyOfPorts)
            {
                var candidates = ResolvePort(context, sub, fromTrigger ? trigger : null);
                if (state.IsMany)
                {
                    result.AddRange(candidates);
                }
                else if (candidates.Count > 0)
                {
                    result.Add(candidates[^1]);
                }
            }
            return Distinct(result);
        }

        var triggerHit = trigger is not null && port.IsTrigger && port.MatchesEvent(trigger, context);
        if (triggerHit)
        {
            var artifact = trigger!.Type == EventType.ArtifactDeleted
                ? context.LastDeleted(trigger.ArtifactId)
                : context.Get(trigger.ArtifactId);
            if (artifact is not null && port.MatchesArtifact(artifact))
            {
                result.Add(artifact);
            }
        }

        if (state.IsMany)
        {
            foreach (var artifact in context.List(state.ArtifactType, state.IncludeSubclasses))
            {
                if (port.MatchesArtifact(artifact))
                {
                    result.Add(artifact);
                }
            }
            return Distinct(result);
        }

        if (result.Count > 0)
        {
            return result;
        }

        var latest = context.List(state.ArtifactType, state.IncludeSubclasses)
            .LastOrDefault(port.MatchesArtifact);
        if (latest is not null)
        {
            result.Add(latest);
        }
        return result;
    }

    private static List<IArtifact> Distinct(List<IArtifact> items)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        return items.Where(a => seen.Add(a.Id)).ToList();
    }
}
