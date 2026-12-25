namespace Reactifact;

/// <summary>Compiled node with input resolution, join correlation and event matching helpers.</summary>
internal sealed class CompiledNode(NodeSpec spec, string expectationManifestSha256 = "")
{
    public NodeSpec Spec { get; } = spec;
    public string Name => Spec.Name;
    public int Priority => Spec.Priority;
    public IReadOnlyList<KeyValuePair<string, Port>> Bindings => Spec.Bindings;
    public string? Provenance => Spec.Provenance;
    public Scope? Scope => Spec.Scope;
    public Type OutputType => Spec.OutputType;
    public FlowStage? Stage => Spec.Stage;
    public IReadOnlyList<Expectation> Expectations => Spec.Expectations;
    public ExpectationAction OnExpectationViolation => Spec.OnExpectationViolation;
    public string ExpectationManifestSha256 { get; } = expectationManifestSha256;

    public bool MatchesEvent(ArtifactEvent evt, IReadOnlyContext context) =>
        Bindings.Any(b => b.Value.IsTrigger && b.Value.MatchesEvent(evt, context));

    public bool IsMatchDebounced(ArtifactEvent evt, IReadOnlyContext context)
    {
        var matching = Bindings.Where(b => b.Value.IsTrigger && b.Value.MatchesEvent(evt, context)).ToList();
        return matching.Count > 0 && matching.All(b => b.Value.IsDebounced);
    }

    public ResolvedInputs Resolve(
        IReadOnlyContext context,
        ArtifactEvent? trigger,
        JoinGroup? joinGroup = null,
        string? joinKey = null)
    {
        var scope = Scope;
        object? scopeValue = null;
        var scoped = scope is not null && trigger is not null;
        if (scoped)
        {
            var triggerArtifact = trigger!.Type == EventType.ArtifactDeleted
                ? context.LastDeleted(trigger.ArtifactId)
                : context.Get(trigger.ArtifactId);
            if (triggerArtifact is not null)
            {
                scopeValue = ScopeValues.Value(scope!, triggerArtifact);
            }
            else
            {
                scoped = false;
            }
        }

        var map = new Dictionary<string, List<IArtifact>>(StringComparer.Ordinal);
        foreach (var binding in Bindings)
        {
            map[binding.Key] = ResolvePort(
                context,
                binding.Value,
                trigger,
                joinGroup,
                joinKey,
                scoped,
                scope,
                scopeValue);
        }
        return new ResolvedInputs(map);
    }

    public bool GatePasses(ResolvedInputs inputs) =>
        Bindings.All(b => b.Value.IsOptional || inputs.All(b.Key).Count > 0);

    private static List<IArtifact> ResolvePort(
        IReadOnlyContext context,
        Port port,
        ArtifactEvent? trigger,
        JoinGroup? joinGroup,
        string? joinKey,
        bool scoped,
        Scope? scope,
        object? scopeValue)
    {
        var result = new List<IArtifact>();
        var state = port.State;

        bool Accept(IArtifact artifact)
        {
            if (!port.MatchesArtifact(artifact))
            {
                return false;
            }
            if (state.Join is { } group && joinGroup is not null && ReferenceEquals(group, joinGroup))
            {
                var key = state.JoinMember!.Key(artifact.Data) ?? "";
                if (!string.Equals(key, joinKey ?? "", StringComparison.Ordinal))
                {
                    return false;
                }
            }
            if (scoped && !state.IsUnscoped && scope is not null &&
                !ScopeValues.Matches(scope, artifact, scopeValue))
            {
                return false;
            }
            return true;
        }

        if (state.AnyOfPorts is not null)
        {
            var fromTrigger = trigger is not null && port.IsTrigger && port.MatchesEvent(trigger, context);
            foreach (var sub in state.AnyOfPorts)
            {
                var candidates = ResolvePort(
                    context,
                    sub,
                    fromTrigger ? trigger : null,
                    joinGroup,
                    joinKey,
                    scoped,
                    scope,
                    scopeValue);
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

        if (state.Join is not null && joinGroup is not null && ReferenceEquals(state.Join, joinGroup))
        {
            var joinCandidates = new List<IArtifact>();
            var triggerHit = trigger is not null && port.IsTrigger && port.MatchesEvent(trigger, context);
            if (triggerHit)
            {
                var artifact = trigger!.Type == EventType.ArtifactDeleted
                    ? context.LastDeleted(trigger.ArtifactId)
                    : context.Get(trigger.ArtifactId);
                if (artifact is not null && Accept(artifact))
                {
                    joinCandidates.Add(artifact);
                }
            }
            foreach (var artifact in context.List(state.ArtifactType, state.IncludeSubclasses))
            {
                if (Accept(artifact))
                {
                    joinCandidates.Add(artifact);
                }
            }
            joinCandidates = Distinct(joinCandidates);
            if (joinCandidates.Count == 0)
            {
                return result;
            }
            IArtifact selected;
            if (joinCandidates.Count == 1)
            {
                selected = joinCandidates[0];
            }
            else
            {
                try
                {
                    selected = joinGroup.OnDuplicate.Select(joinKey ?? "", joinCandidates);
                }
                catch (AmbiguousJoinError error)
                {
                    throw error.WithArtifactTarget(state.ArtifactType, state.JoinMember?.Key);
                }
            }
            result.Add(selected);
            return result;
        }

        var triggerHitDefault = trigger is not null && port.IsTrigger && port.MatchesEvent(trigger, context);
        if (triggerHitDefault)
        {
            var artifact = trigger!.Type == EventType.ArtifactDeleted
                ? context.LastDeleted(trigger.ArtifactId)
                : context.Get(trigger.ArtifactId);
            if (artifact is not null && Accept(artifact))
            {
                result.Add(artifact);
            }
        }

        if (state.IsMany)
        {
            foreach (var artifact in context.List(state.ArtifactType, state.IncludeSubclasses))
            {
                if (Accept(artifact))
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

        var latest = context.List(state.ArtifactType, state.IncludeSubclasses).LastOrDefault(Accept);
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
