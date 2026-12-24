namespace Reactifact;

/// <summary>Filesystem source with deterministic keyword search over text files.</summary>
public sealed class FileSystemSource : ISource
{
    private readonly string _root;
    private readonly IReadOnlyList<string> _extensions;
    private readonly Func<string, string, double> _scorer;

    /// <summary>Creates a filesystem source.</summary>
    public FileSystemSource(
        string root,
        string sourceId = "filesystem",
        IEnumerable<string>? extensions = null,
        Func<string, string, double>? scorer = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        _root = Path.GetFullPath(root);
        SourceId = sourceId;
        _extensions = (extensions ?? [".md", ".txt"]).Select(extension => extension.ToLowerInvariant()).ToArray();
        _scorer = scorer ?? TokenScorer.Score;
    }

    /// <inheritdoc />
    public string SourceId { get; }

    /// <inheritdoc />
    public bool Preferred => false;

    /// <summary>Directory root.</summary>
    public string Root => _root;

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<SourceRef>> SearchAsync(string query, int limit = 10, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!Directory.Exists(_root))
        {
            return ValueTask.FromResult<IReadOnlyList<SourceRef>>([]);
        }
        var results = new List<SourceRef>();
        foreach (var path in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories)
                     .Where(path => _extensions.Contains(Path.GetExtension(path).ToLowerInvariant()))
                     .OrderBy(path => path, StringComparer.Ordinal))
        {
            string content;
            try
            {
                content = File.ReadAllText(path);
            }
            catch (IOException)
            {
                continue;
            }
            var score = _scorer(content, query);
            if (score <= 0)
            {
                continue;
            }
            var locator = Path.GetRelativePath(_root, path).Replace('\\', '/');
            var normalized = string.Join(" ", content.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            results.Add(new SourceRef
            {
                SourceId = SourceId,
                Locator = locator,
                Score = Math.Round(score, 3),
                Title = Path.GetFileName(path),
                Excerpt = normalized[..Math.Min(200, normalized.Length)],
            });
        }
        var ordered = results.OrderByDescending(item => item.Score ?? 0.0).Take(limit).ToArray();
        return ValueTask.FromResult<IReadOnlyList<SourceRef>>(ordered);
    }

    /// <inheritdoc />
    public ValueTask<object?> ResolveAsync(SourceRef reference, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(reference);
        cancellationToken.ThrowIfCancellationRequested();
        var fullPath = Path.Combine(_root, reference.Locator);
        if (!File.Exists(fullPath))
        {
            throw new FileNotFoundException($"File not found: {fullPath}");
        }
        return ValueTask.FromResult<object?>(File.ReadAllText(fullPath));
    }

    /// <summary>Reads raw file bytes and pins their digest with the decoded text.</summary>
    public async ValueTask<ResolvedSource> ResolveCapturedAsync(
        SourceRef reference,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(reference);
        cancellationToken.ThrowIfCancellationRequested();
        var fullPath = Path.Combine(_root, reference.Locator);
        if (!File.Exists(fullPath))
        {
            throw new FileNotFoundException($"File not found: {fullPath}");
        }
        var data = await File.ReadAllBytesAsync(fullPath, cancellationToken).ConfigureAwait(false);
        var suffix = Path.GetExtension(fullPath).ToLowerInvariant();
        var contentType = suffix is ".md" or ".markdown" ? "text/markdown" : "text/plain";
        return new ResolvedSource
        {
            Content = System.Text.Encoding.UTF8.GetString(data),
            Raw = data,
            ContentType = contentType,
            Complete = true,
        };
    }
}
