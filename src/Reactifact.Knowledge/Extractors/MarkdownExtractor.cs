using System.Text;

namespace Reactifact.Knowledge;

/// <summary>Splits plain text or Markdown on ATX heading lines.</summary>
public sealed class MarkdownExtractor : IExtractor
{
    /// <inheritdoc />
    public ValueTask<Document> ExtractAsync(RawDocument document, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        cancellationToken.ThrowIfCancellationRequested();
        var text = Encoding.UTF8.GetString(document.Data);
        var sections = new List<Section>();
        var heading = "";
        var body = new List<string>();
        var firstHeading = "";
        foreach (var rawLine in SplitLines(text))
        {
            var stripped = rawLine.Trim();
            var level = HeadingLevel(stripped);
            if (level is not null)
            {
                if (heading.Length > 0 || body.Count > 0)
                {
                    sections.Add(new Section(heading, string.Join("\n", body).Trim()));
                }
                var current = stripped[level.Value..].Trim();
                if (firstHeading.Length == 0)
                {
                    firstHeading = current;
                }
                heading = current;
                body = [];
            }
            else
            {
                body.Add(rawLine);
            }
        }
        sections.Add(new Section(heading, string.Join("\n", body).Trim()));
        return ValueTask.FromResult(new Document
        {
            Uri = document.Uri,
            Title = firstHeading.Length > 0 ? firstHeading : DocumentTitle.Of(document),
            Sections = sections,
            Metadata = new Dictionary<string, object?>(document.Metadata),
        });
    }

    private static IEnumerable<string> SplitLines(string text)
    {
        using var reader = new StringReader(text);
        while (reader.ReadLine() is { } line)
        {
            yield return line;
        }
    }

    private static int? HeadingLevel(string line)
    {
        var hashes = 0;
        while (hashes < line.Length && line[hashes] == '#')
        {
            hashes++;
        }
        return hashes is >= 1 and <= 6 && line.Length > hashes && line[hashes] == ' ' ? hashes : null;
    }
}
