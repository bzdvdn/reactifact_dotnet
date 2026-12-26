using System.Text;

namespace Reactifact.Knowledge;

/// <summary>Ingests text files under a directory with content-hash fingerprints.</summary>
public sealed class FilesystemConnector : IListingConnector
{
    private readonly string _root;
    private readonly IReadOnlyList<string> _extensions;
    private readonly bool _includeHidden;

    /// <summary>Creates a filesystem connector.</summary>
    public FilesystemConnector(
        string root,
        string sourceId = "filesystem",
        IEnumerable<string>? extensions = null,
        bool includeHidden = false,
        string contentType = "text/markdown")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        _root = Path.GetFullPath(root);
        SourceId = sourceId;
        _extensions = (extensions ?? [".md", ".txt"]).Select(extension => extension.ToLowerInvariant()).ToArray();
        _includeHidden = includeHidden;
        ContentTypeValue = contentType;
    }

    /// <inheritdoc />
    public string SourceId { get; }

    /// <summary>Content type assigned to fetched files.</summary>
    public string ContentTypeValue { get; }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<DocumentMeta>> ListDocumentsAsync(
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var result = new List<DocumentMeta>();
        foreach (var path in Paths())
        {
            var uri = Relative(path);
            var bytes = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
            result.Add(new DocumentMeta
            {
                Uri = uri,
                StepId = uri,
                Fingerprint = ContentHash.Sha256(bytes),
                ContentType = ContentTypeValue,
            });
        }
        return result;
    }

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<RawDocument>> FetchAsync(CancellationToken cancellationToken = default) =>
        FetchAsync(null, cancellationToken);

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<RawDocument>> FetchAsync(
        IReadOnlySet<string>? uris, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var result = new List<RawDocument>();
        foreach (var path in Paths())
        {
            var uri = Relative(path);
            if (uris is not null && !uris.Contains(uri))
            {
                continue;
            }
            result.Add(RawDocument.FromText(
                stepId: uri,
                uri: uri,
                text: await File.ReadAllTextAsync(path, Encoding.UTF8, cancellationToken).ConfigureAwait(false),
                title: Path.GetFileNameWithoutExtension(path),
                metadata: new Dictionary<string, object?>
                {
                    ["sourceUrl"] = path,
                    ["title"] = Path.GetFileNameWithoutExtension(path),
                },
                contentType: ContentTypeValue));
        }
        return result;
    }

    private IEnumerable<string> Paths()
    {
        if (!Directory.Exists(_root))
        {
            if (File.Exists(_root))
            {
                throw new SourceException($"filesystem root is not a directory: {_root}");
            }
            throw new SourceException($"filesystem root does not exist: {_root}");
        }
        return Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories)
            .Where(path => _extensions.Contains(Path.GetExtension(path).ToLowerInvariant()))
            .Where(path =>
            {
                if (_includeHidden)
                {
                    return true;
                }
                var relative = Path.GetRelativePath(_root, path);
                return !relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                    .Any(part => part.StartsWith('.'));
            })
            .OrderBy(path => Path.GetRelativePath(_root, path), StringComparer.Ordinal);
    }

    private string Relative(string path) =>
        Path.GetRelativePath(_root, path).Replace('\\', '/');
}
