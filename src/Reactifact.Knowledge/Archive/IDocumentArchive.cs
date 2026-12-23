namespace Reactifact.Knowledge;

/// <summary>Optional full-text archive of extracted documents by (source, uri).</summary>
public interface IDocumentArchive
{
    /// <summary>Stores or replaces an extracted document.</summary>
    ValueTask PutAsync(string sourceId, Document document, CancellationToken cancellationToken = default);
    /// <summary>Reads a document by URI and optional source id.</summary>
    ValueTask<Document?> GetAsync(string uri, string? sourceId = null, CancellationToken cancellationToken = default);
    /// <summary>Lists archived documents in one source (or all sources).</summary>
    ValueTask<IReadOnlyList<Document>> ListDocumentsAsync(string? sourceId = null, CancellationToken cancellationToken = default);
    /// <summary>Deletes archived documents in one source that are not in <paramref name="uris"/>.</summary>
    ValueTask ReconcileAsync(string sourceId, IReadOnlySet<string> uris, CancellationToken cancellationToken = default);
}
