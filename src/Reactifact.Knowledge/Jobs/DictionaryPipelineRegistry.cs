namespace Reactifact.Knowledge;

/// <summary>Registry over source-id to pipeline-factory delegates.</summary>
public sealed class DictionaryPipelineRegistry : IPipelineRegistry
{
    private readonly Dictionary<string, Func<KnowledgePipeline>> _factories;

    /// <summary>Creates a registry from factories.</summary>
    public DictionaryPipelineRegistry(IReadOnlyDictionary<string, Func<KnowledgePipeline>> factories)
    {
        ArgumentNullException.ThrowIfNull(factories);
        _factories = new Dictionary<string, Func<KnowledgePipeline>>(factories, StringComparer.Ordinal);
    }

    /// <inheritdoc />
    public IReadOnlyList<string> Sources => _factories.Keys.OrderBy(id => id, StringComparer.Ordinal).ToArray();

    /// <inheritdoc />
    public KnowledgePipeline Build(string sourceId)
    {
        if (!_factories.TryGetValue(sourceId, out var factory))
        {
            var known = Sources.Count == 0 ? "none" : string.Join(", ", Sources);
            throw new ConfigException($"unknown knowledge source '{sourceId}'; registered: {known}");
        }
        return factory();
    }
}
