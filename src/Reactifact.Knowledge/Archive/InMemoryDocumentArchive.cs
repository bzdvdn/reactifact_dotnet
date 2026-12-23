using System.Collections.Concurrent;

namespace Reactifact.Knowledge;

/// <summary>In-memory full-text document archive.</summary>
public sealed class InMemoryDocumentArchive : IDocumentArchive
{
    private readonly ConcurrentDictionary<(string SourceId, string Uri), Document> _documents = new();

    /// <inheritdoc />
    public ValueTask PutAsync(string sourceId, Document document, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        cancellationToken.ThrowIfCancellationRequested();
        _documents[(sourceId, document.Uri)] = document;
        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public ValueTask<Document?> GetAsync(string uri, string? sourceId = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (sourceId is not null)
        {
            return ValueTask.FromResult(_documents.TryGetValue((sourceId, uri), out var document) ? document : null);
        }
        return ValueTask.FromResult(_documents.Values.FirstOrDefault(item => item.Uri == uri));
    }

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<Document>> ListDocumentsAsync(string? sourceId = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var documents = _documents
            .Where(pair => sourceId is null || pair.Key.SourceId == sourceId)
            .OrderBy(pair => pair.Key.SourceId, StringComparer.Ordinal)
            .ThenBy(pair => pair.Key.Uri, StringComparer.Ordinal)
            .Select(pair => pair.Value)
            .ToArray();
        return ValueTask.FromResult<IReadOnlyList<Document>>(documents);
    }

    /// <inheritdoc />
    public ValueTask ReconcileAsync(string sourceId, IReadOnlySet<string> uris, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        foreach (var pair in _documents.ToArray())
        {
            if (pair.Key.SourceId == sourceId && !uris.Contains(pair.Key.Uri))
            {
                _documents.TryRemove(pair.Key, out _);
            }
        }
        return ValueTask.CompletedTask;
    }
}
