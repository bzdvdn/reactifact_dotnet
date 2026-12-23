using System.Text;

namespace Reactifact.Knowledge;

/// <summary>Turns CSV rows into Markdown table sections.</summary>
public sealed class CsvExtractor : IExtractor
{
    /// <summary>Creates a CSV extractor.</summary>
    public CsvExtractor(int rowsPerSection = 100)
    {
        RowsPerSection = Math.Max(1, rowsPerSection);
    }

    /// <summary>Rows per generated section.</summary>
    public int RowsPerSection { get; }

    /// <inheritdoc />
    public ValueTask<Document> ExtractAsync(RawDocument document, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        cancellationToken.ThrowIfCancellationRequested();
        var text = Encoding.UTF8.GetString(document.Data).TrimStart('\uFEFF');
        var rows = ParseRows(text);
        var title = DocumentTitle.Of(document);
        if (rows.Count == 0)
        {
            return ValueTask.FromResult(new Document
            {
                Uri = document.Uri,
                Title = title,
                Metadata = new Dictionary<string, object?>(document.Metadata),
            });
        }
        var header = rows[0];
        var width = header.Count;
        var sections = new List<Section>();
        for (var start = 1; start < rows.Count; start += RowsPerSection)
        {
            var block = rows.Skip(start).Take(RowsPerSection).ToArray();
            var end = start + block.Length - 1;
            var lines = new List<string>
            {
                "| " + string.Join(" | ", header) + " |",
                "| " + string.Join(" | ", header.Select(_ => "---")) + " |",
            };
            foreach (var row in block)
            {
                var padded = row.Take(width).Concat(Enumerable.Repeat("", Math.Max(0, width - row.Count))).ToArray();
                lines.Add("| " + string.Join(" | ", padded) + " |");
            }
            sections.Add(new Section($"{title} (rows {start}-{end})", string.Join("\n", lines)));
        }
        return ValueTask.FromResult(new Document
        {
            Uri = document.Uri,
            Title = title,
            Sections = sections,
            Metadata = new Dictionary<string, object?>(document.Metadata),
        });
    }

    private static List<List<string>> ParseRows(string text)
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
                    row.Add(field.ToString());
                    field.Clear();
                    break;
                case '\r':
                    break;
                case '\n':
                    row.Add(field.ToString());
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
            row.Add(field.ToString());
            rows.Add(row);
        }
        return rows.Where(cells => cells.Any(cell => cell.Length > 0)).ToList();
    }
}
