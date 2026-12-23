using System.Xml.Linq;

namespace Reactifact.Knowledge;

/// <summary>Extracts DOCX headings, paragraphs and tables into canonical sections.</summary>
public sealed class DocxExtractor : IExtractor
{
    private static readonly XNamespace Word = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";

    /// <inheritdoc />
    public ValueTask<Document> ExtractAsync(RawDocument document, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        cancellationToken.ThrowIfCancellationRequested();
        OoxmlGuard.Check(document.Data);
        var xml = OoxmlGuard.ReadEntry(document.Data, "word/document.xml")
                  ?? throw new KnowledgeException("DOCX has no word/document.xml");
        XDocument parsed;
        try
        {
            parsed = XDocument.Parse(xml);
        }
        catch (System.Xml.XmlException ex)
        {
            throw new KnowledgeException("invalid DOCX document XML", ex);
        }
        var body = parsed.Root?.Element(Word + "body")
                   ?? throw new KnowledgeException("DOCX has no document body");
        var title = DocumentTitle.Of(document);
        var stem = Path.GetFileNameWithoutExtension(document.Uri);
        var sections = new List<Section>();
        var heading = "";
        var lines = new List<string>();

        void Flush()
        {
            if (heading.Length > 0 || lines.Count > 0)
            {
                sections.Add(new Section(heading, string.Join("\n", lines).Trim()));
            }
            lines = [];
        }

        foreach (var paragraph in body.Descendants(Word + "p").Where(p => !p.Ancestors(Word + "tbl").Any()))
        {
            var text = ParagraphText(paragraph);
            if (text.Length == 0)
            {
                continue;
            }
            var style = paragraph.Element(Word + "pPr")?.Element(Word + "pStyle")?.Attribute(Word + "val")?.Value ?? "";
            if (style.StartsWith("Heading", StringComparison.OrdinalIgnoreCase) ||
                style.Equals("Title", StringComparison.OrdinalIgnoreCase))
            {
                Flush();
                heading = text;
                if (title.Length == 0 || string.Equals(title, stem, StringComparison.Ordinal) ||
                    title == DocumentTitle.Of(new RawDocument { Uri = document.Uri }))
                {
                    title = text;
                }
            }
            else
            {
                lines.Add(text);
            }
        }
        Flush();

        var tableIndex = 1;
        foreach (var table in body.Descendants(Word + "tbl"))
        {
            var rows = new List<string>();
            foreach (var row in table.Elements(Word + "tr"))
            {
                var cells = row.Elements(Word + "tc")
                    .Select(cell => string.Join("\n", cell.Descendants(Word + "p").Select(ParagraphText).Where(text => text.Length > 0)).Trim())
                    .ToArray();
                if (cells.Length > 0)
                {
                    rows.Add(string.Join(" | ", cells));
                }
            }
            if (rows.Count > 0)
            {
                sections.Add(new Section($"Table {tableIndex}", string.Join("\n", rows)));
            }
            tableIndex++;
        }
        return ValueTask.FromResult(new Document
        {
            Uri = document.Uri,
            Title = title,
            Sections = sections,
            Metadata = new Dictionary<string, object?>(document.Metadata),
        });
    }

    private static string ParagraphText(XElement paragraph)
    {
        var builder = new System.Text.StringBuilder();
        foreach (var node in paragraph.Descendants())
        {
            if (node.Name == Word + "t")
            {
                builder.Append(node.Value);
            }
            else if (node.Name == Word + "tab")
            {
                builder.Append('\t');
            }
            else if (node.Name == Word + "br" || node.Name == Word + "cr")
            {
                builder.Append('\n');
            }
        }
        return builder.ToString().Trim();
    }
}
