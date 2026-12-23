namespace Reactifact.Knowledge;

/// <summary>Builds an ingestion pipeline for a source id inside a worker process.</summary>
public interface IPipelineRegistry
{
    /// <summary>Registered source ids.</summary>
    IReadOnlyList<string> Sources { get; }

    /// <summary>Builds the pipeline for <paramref name="sourceId"/>.</summary>
    KnowledgePipeline Build(string sourceId);
}
