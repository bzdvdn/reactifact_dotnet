using System.Text;

namespace Reactifact.Knowledge;

/// <summary>In-memory listing connector for tests, profiles and small static corpora.</summary>
public sealed class InMemoryConnector : IListingConnector
{
    private readonly Dictionary<string, byte[]> _documents;
    private readonly Dictionary<string, string> _contentTypes;

    /// <summary>Creates a connector over URI-to-bytes documents.</summary>
    public InMemoryConnector(
        IReadOnlyDictionary<string, byte[]> documents,
        string sourceId = "memory",
        IReadOnlyDictionary<string, string>? contentTypes = null)
    {
        ArgumentNullException.ThrowIfNull(documents);
        _documents = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var pair in documents)
        {
            _documents[pair.Key] = pair.Value;
        }
        SourceId = sourceId;
        _contentTypes = contentTypes is null
            ? new Dictionary<string, string>(StringComparer.Ordinal)
            : new Dictionary<string, string>(contentTypes, StringComparer.Ordinal);
    }

    /// <summary>Creates a connector over UTF-8 text documents.</summary>
    public static InMemoryConnector FromText(
        IReadOnlyDictionary<string, string> documents,
        string sourceId = "memory",
        IReadOnlyDictionary<string, string>? contentTypes = null) =>
        new(documents.ToDictionary(pair => pair.Key, pair => Encoding.UTF8.GetBytes(pair.Value), StringComparer.Ordinal),
            sourceId, contentTypes);

    /// <inheritdoc />
    public string SourceId { get; }

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<DocumentMeta>> ListDocumentsAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var result = _documents.Keys.OrderBy(uri => uri, StringComparer.Ordinal)
            .Select(uri => new DocumentMeta
            {
                Uri = uri,
                StepId = uri,
                Fingerprint = ContentHash.Sha256(_documents[uri]),
                ContentType = ContentType(uri),
            }).ToArray();
        return ValueTask.FromResult<IReadOnlyList<DocumentMeta>>(result);
    }

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<RawDocument>> FetchAsync(CancellationToken cancellationToken = default) =>
        FetchAsync(null, cancellationToken);

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<RawDocument>> FetchAsync(IReadOnlySet<string>? uris, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        IEnumerable<string> selected = uris is null
            ? _documents.Keys.OrderBy(uri => uri, StringComparer.Ordinal)
            : uris.Where(_documents.ContainsKey).OrderBy(uri => uri, StringComparer.Ordinal).ToArray();
        var result = selected.Select(uri => new RawDocument
        {
            StepId = uri,
            Uri = uri,
            ContentType = ContentType(uri),
            Data = _documents[uri],
            Metadata = new Dictionary<string, object?>
            {
                ["sourceUrl"] = uri,
                ["title"] = Path.GetFileNameWithoutExtension(uri),
            },
        }).ToArray();
        return ValueTask.FromResult<IReadOnlyList<RawDocument>>(result);
    }

    private string ContentType(string uri) =>
        _contentTypes.TryGetValue(uri, out var type) && !string.IsNullOrWhiteSpace(type)
            ? type
            : ContentTypes.ForUri(uri);
}
