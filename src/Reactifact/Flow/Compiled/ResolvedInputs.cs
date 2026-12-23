namespace Reactifact;

/// <summary>Inputs resolved for one node execution against a context snapshot.</summary>
internal sealed class ResolvedInputs(IReadOnlyDictionary<string, List<IArtifact>> map)
{
    public IReadOnlyDictionary<string, List<IArtifact>> Map { get; } = map;

    public IReadOnlyList<IArtifact> All(string name) =>
        Map.TryGetValue(name, out var list) ? list : [];

    public IArtifact? Latest(string name)
    {
        var all = All(name);
        return all.Count == 0 ? null : all[^1];
    }

    public IEnumerable<string> ArtifactIds => Map.Values.SelectMany(v => v).Select(a => a.Id);
}
