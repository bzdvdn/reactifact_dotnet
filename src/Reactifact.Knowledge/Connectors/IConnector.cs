namespace Reactifact.Knowledge;

/// <summary>Produces raw documents for a pipeline run.</summary>
public interface IConnector
{
    /// <summary>Stable connector/source id.</summary>
    string SourceId { get; }

    /// <summary>Fetches every document this connector currently exposes.</summary>
    ValueTask<IReadOnlyList<RawDocument>> FetchAsync(CancellationToken cancellationToken = default);
}
