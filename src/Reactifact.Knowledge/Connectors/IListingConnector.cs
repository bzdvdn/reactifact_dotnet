namespace Reactifact.Knowledge;

/// <summary>A connector that can list document fingerprints before fetching bodies.</summary>
public interface IListingConnector : IConnector
{
    /// <summary>Returns one metadata entry per document with a listing fingerprint.</summary>
    ValueTask<IReadOnlyList<DocumentMeta>> ListDocumentsAsync(CancellationToken cancellationToken = default);

    /// <summary>Fetches only the given URIs, or all documents when <paramref name="uris"/> is null.</summary>
    ValueTask<IReadOnlyList<RawDocument>> FetchAsync(
        IReadOnlySet<string>? uris,
        CancellationToken cancellationToken = default);
}
