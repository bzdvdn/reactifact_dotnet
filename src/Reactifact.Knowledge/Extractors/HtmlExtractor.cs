using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace Reactifact.Knowledge;

/// <summary>Extracts heading/body pairs from static HTML.</summary>
public sealed partial class HtmlExtractor : IExtractor
{
    /// <inheritdoc />
    public ValueTask<Document> ExtractAsync(RawDocument document, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        cancellationToken.ThrowIfCancellationRequested();
        var text = Encoding.UTF8.GetString(document.Data);
        var parts = HeadingRegex().Split(text);
        var sections = new List<Section>();
        var lead = Clean(parts[0]);
        if (lead.Length > 0)
        {
            sections.Add(new Section("", lead));
        }
        for (var index = 1; index + 2 < parts.Length; index += 3)
        {
            var heading = StripTags(parts[index + 1]).Trim();
            var body = Clean(parts[index + 2]);
            sections.Add(new Section(heading, body));
        }
        return ValueTask.FromResult(new Document
        {
            Uri = document.Uri,
            Title = sections.Count > 0 && sections[0].Heading.Length > 0
                ? sections[0].Heading
                : DocumentTitle.Of(document),
            Sections = sections,
            Metadata = new Dictionary<string, object?>(document.Metadata),
        });
    }

    private static string StripTags(string text) => WebUtility.HtmlDecode(TagRegex().Replace(text, " "));

    private static string Clean(string text) => string.Join(" ", StripTags(text).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    [GeneratedRegex(@"(?is)<h([1-6])[^>]*>(.*?)</h\1>")]
    private static partial Regex HeadingRegex();

    [GeneratedRegex(@"<[^>]+>")]
    private static partial Regex TagRegex();
}
