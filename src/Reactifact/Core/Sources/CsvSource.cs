using System.Text;

namespace Reactifact;

/// <summary>CSV source preserving tabular structure (columns + rows) instead of flattening to text.</summary>
public sealed class CsvSource : ISource
{
    private readonly string _root;
    private readonly IReadOnlyList<string> _extensions;
    private readonly Func<string, string, double> _scorer;

    /// <summary>Creates a CSV source.</summary>
    public CsvSource(
        string root,
        string sourceId = "csv",
        IEnumerable<string>? extensions = null,
        Func<string, string, double>? scorer = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        _root = Path.GetFullPath(root);
        SourceId = sourceId;
        _extensions = (extensions ?? [".csv"]).Select(extension => extension.ToLowerInvariant()).ToArray();
        _scorer = scorer ?? TokenScorer.Score;
    }

    /// <inheritdoc />
    public string SourceId { get; }

    /// <inheritdoc />
    public bool Preferred => false;

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<SourceRef>> SearchAsync(
        string query, int limit = 10, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!Directory.Exists(_root))
        {
            return [];
        }
        var results = new List<SourceRef>();
        foreach (var path in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories)
                     .Where(path => _extensions.Contains(Path.GetExtension(path).ToLowerInvariant()))
                     .OrderBy(path => path, StringComparer.Ordinal))
        {
            List<List<string>> rows;
            try
            {
                rows = ReadRows(await File.ReadAllTextAsync(path, Encoding.UTF8, cancellationToken)
                    .ConfigureAwait(false));
            }
            catch (IOException)
            {
                continue;
            }
            if (rows.Count == 0)
            {
                continue;
            }
            var header = rows[0];
            var sample = rows.Skip(1).Take(5).ToArray();
            var flat = string.Join(" ", header) + " " + string.Join(" ", sample.Select(row => string.Join(" ", row)));
            var score = _scorer($"{Path.GetFileName(path)} {flat}", query);
            if (score <= 0)
            {
                continue;
            }
            var excerpt = sample.Length > 0 ? string.Join(" | ", sample[0]) : string.Join(" | ", header);
            results.Add(new SourceRef
            {
                SourceId = SourceId,
                Locator = Path.GetRelativePath(_root, path).Replace('\\', '/'),
                Metadata = new Dictionary<string, object?> { ["structured"] = true },
                Score = Math.Round(score, 3),
                Title = Path.GetFileName(path),
                Excerpt = excerpt.Length > 200 ? excerpt[..200] : excerpt,
            });
        }
        var ordered = results.OrderByDescending(item => item.Score ?? 0.0).Take(limit).ToArray();
        return ordered;
    }

    /// <inheritdoc />
    public async ValueTask<object?> ResolveAsync(SourceRef reference, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(reference);
        cancellationToken.ThrowIfCancellationRequested();
        var fullPath = Path.Combine(_root, reference.Locator);
        if (!File.Exists(fullPath))
        {
            throw new FileNotFoundException($"File not found: {fullPath}");
        }
        var rows = ReadRows(await File.ReadAllTextAsync(fullPath, Encoding.UTF8, cancellationToken)
            .ConfigureAwait(false));
        return ToTable(rows);
    }

    /// <summary>Returns parsed rows plus the original CSV bytes' digest.</summary>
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
        var rows = ReadRows(Encoding.UTF8.GetString(data));
        return new ResolvedSource
        {
            Content = ToTable(rows),
            Raw = data,
            ContentType = "text/csv",
            Complete = true,
        };
    }

    private static SourceTable ToTable(List<List<string>> rows) =>
        rows.Count == 0
            ? new SourceTable([], [])
            : new SourceTable(rows[0], rows.Skip(1).Select(row => (IReadOnlyList<string>)row).ToArray());

    private static List<List<string>> ReadRows(string text)
    {
        var rows = new List<List<string>>();
        var row = new List<string>();
        var field = new StringBuilder();
        var quoted = false;
        for (var index = 0; index < text.Length; index++)
        {
            var ch = text[index];
            if (quoted)
            {
                if (ch == '"')
                {
                    if (index + 1 < text.Length && text[index + 1] == '"')
                    {
                        field.Append('"');
                        index++;
                    }
                    else
                    {
                        quoted = false;
                    }
                }
                else
                {
                    field.Append(ch);
                }
                continue;
            }
            switch (ch)
            {
                case '"':
                    quoted = true;
                    break;
                case ',':
                    row.Add(field.ToString().Trim());
                    field.Clear();
                    break;
                case '\r':
                    break;
                case '\n':
                    row.Add(field.ToString().Trim());
                    field.Clear();
                    rows.Add(row);
                    row = [];
                    break;
                default:
                    field.Append(ch);
                    break;
            }
        }
        if (field.Length > 0 || row.Count > 0)
        {
            row.Add(field.ToString().Trim());
            rows.Add(row);
        }
        return rows.Where(cells => cells.Count > 0).ToList();
    }
}
