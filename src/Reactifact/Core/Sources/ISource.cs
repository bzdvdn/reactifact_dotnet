namespace Reactifact;

/// <summary>Query-time retrieval capability: search for references and resolve them.</summary>
public interface ISource
{
    /// <summary>Stable source id registered in <see cref="RuntimeResources"/>.</summary>
    string SourceId { get; }

    /// <summary>Sorting hint: preferred sources (for example vector RAG) are polled first.</summary>
    bool Preferred { get; }

    /// <summary>Finds references relevant to a query; default is no search support.</summary>
    ValueTask<IReadOnlyList<SourceRef>> SearchAsync(string query, int limit = 10, CancellationToken cancellationToken = default) =>
        ValueTask.FromResult<IReadOnlyList<SourceRef>>([]);

    /// <summary>Resolves a reference into text or a <see cref="SourceTable"/>.</summary>
    ValueTask<object?> ResolveAsync(SourceRef reference, CancellationToken cancellationToken = default);
}
