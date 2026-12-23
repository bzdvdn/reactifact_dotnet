using System.IO.Compression;
using System.Xml.Linq;

namespace Reactifact.Knowledge;

/// <summary>Extracts PPTX slides (titles, text frames, tables and optional notes).</summary>
public sealed class PptxExtractor : IExtractor
{
    private static readonly XNamespace Pres = "http://schemas.openxmlformats.org/presentationml/2006/main";
    private static readonly XNamespace Drawing = "http://schemas.openxmlformats.org/drawingml/2006/main";
    private static readonly XNamespace RelNs = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XNamespace PkgRelNs = "http://schemas.openxmlformats.org/package/2006/relationships";
    private static readonly XNamespace DC = "http://purl.org/dc/elements/1.1/";

    /// <summary>Creates a PPTX extractor.</summary>
    public PptxExtractor(bool includeNotes = false)
    {
        IncludeNotes = includeNotes;
    }

    /// <summary>Include speaker notes when true.</summary>
    public bool IncludeNotes { get; }

    /// <inheritdoc />
    public ValueTask<Document> ExtractAsync(RawDocument document, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        cancellationToken.ThrowIfCancellationRequested();
        OoxmlGuard.Check(document.Data);
        using var archive = new ZipArchive(new MemoryStream(document.Data, writable: false), ZipArchiveMode.Read);
        var presentationXml = ReadEntry(archive, "ppt/presentation.xml")
                              ?? throw new KnowledgeException("PPTX has no ppt/presentation.xml");
        var presentation = XDocument.Parse(presentationXml);
        var relationships = ReadRelationships(archive, "ppt/_rels/presentation.xml.rels");
        var slides = new List<Section>();
        var index = 0;
        foreach (var slideId in presentation.Descendants(Pres + "sldId"))
        {
            cancellationToken.ThrowIfCancellationRequested();
            index++;
            var relId = slideId.Attribute(RelNs + "id")?.Value;
            if (relId is null || !relationships.TryGetValue(relId, out var target))
            {
                continue;
            }
            var slidePath = ResolvePath("ppt", target);
            var slideXml = ReadEntry(archive, slidePath);
            if (slideXml is null)
            {
                continue;
            }
            var slide = XDocument.Parse(slideXml);
            var shapes = slide.Descendants(Pres + "sp").ToArray();
            string title = "";
            foreach (var shape in shapes)
            {
                var placeholder = shape.Element(Pres + "nvSpPr")?.Element(Pres + "nvPr")?.Element(Pres + "ph");
                var type = placeholder?.Attribute("type")?.Value ?? "";
                if (type is "title" or "ctrTitle")
                {
                    title = TextBody(shape);
                    if (title.Length > 0)
                    {
                        break;
                    }
                }
            }
            var parts = new List<string>();
            foreach (var shape in shapes)
            {
                var text = TextBody(shape);
                if (text.Length > 0 && text != title)
                {
                    parts.Add(text);
                }
            }
            foreach (var frame in slide.Descendants(Pres + "graphicFrame"))
            {
                var table = frame.Descendants(Drawing + "tbl").FirstOrDefault();
                if (table is null)
                {
                    continue;
                }
                var rows = new List<string>();
                foreach (var row in table.Elements(Drawing + "tr"))
                {
                    var cells = row.Elements(Drawing + "tc")
                        .Select(cell => string.Join("\n", cell.Descendants(Drawing + "p")
                            .Select(ParagraphText)
                            .Where(text => text.Length > 0)).Trim())
                        .ToArray();
                    if (cells.Length > 0)
                    {
                        rows.Add(string.Join(" | ", cells));
                    }
                }
                if (rows.Count > 0)
                {
                    parts.Add(string.Join("\n", rows));
                }
            }
            if (IncludeNotes)
            {
                var notes = ReadNotes(archive, slidePath);
                if (notes.Length > 0)
                {
                    parts.Add("Notes: " + notes);
                }
            }
            if (title.Length > 0 || parts.Count > 0)
            {
                slides.Add(new Section(title.Length > 0 ? title : $"Slide {index}", string.Join("\n\n", parts)));
            }
        }
        var declared = ReadCoreTitle(archive);
        return ValueTask.FromResult(new Document
        {
            Uri = document.Uri,
            Title = !string.IsNullOrWhiteSpace(declared) ? declared : DocumentTitle.Of(document),
            Sections = slides,
            Metadata = new Dictionary<string, object?>(document.Metadata),
        });
    }

    private static string TextBody(XElement shape)
    {
        var body = shape.Element(Pres + "txBody");
        if (body is null)
        {
            return "";
        }
        return string.Join("\n", body.Elements(Drawing + "p")
            .Select(ParagraphText)
            .Where(text => text.Length > 0)).Trim();
    }

    private static string ParagraphText(XElement paragraph) =>
        string.Concat(paragraph.Descendants(Drawing + "t").Select(node => node.Value)).Trim();

    private static string ReadNotes(ZipArchive archive, string slidePath)
    {
        var fileName = slidePath[(slidePath.LastIndexOf('/') + 1)..];
        var directory = slidePath[..(slidePath.LastIndexOf('/') + 1)];
        var rels = ReadRelationships(archive, $"{directory}_rels/{fileName}.rels");
        var notesTarget = rels.Values.FirstOrDefault(target => target.Contains("notesSlide", StringComparison.OrdinalIgnoreCase));
        if (notesTarget is null)
        {
            return "";
        }
        var notesPath = ResolvePath(directory.TrimEnd('/'), notesTarget);
        var xml = ReadEntry(archive, notesPath);
        if (xml is null)
        {
            return "";
        }
        var doc = XDocument.Parse(xml);
        return string.Join("\n", doc.Descendants(Drawing + "p")
            .Select(ParagraphText)
            .Where(text => text.Length > 0)).Trim();
    }

    private static string? ReadCoreTitle(ZipArchive archive)
    {
        var xml = ReadEntry(archive, "docProps/core.xml");
        if (xml is null)
        {
            return null;
        }
        try
        {
            return XDocument.Parse(xml).Descendants(DC + "title").FirstOrDefault()?.Value.Trim();
        }
        catch (System.Xml.XmlException)
        {
            return null;
        }
    }

    private static Dictionary<string, string> ReadRelationships(ZipArchive archive, string path)
    {
        var xml = ReadEntry(archive, path);
        if (xml is null)
        {
            return new Dictionary<string, string>(StringComparer.Ordinal);
        }
        var doc = XDocument.Parse(xml);
        return doc.Root?.Elements(PkgRelNs + "Relationship")
            .Where(element => element.Attribute("Id") is not null && element.Attribute("Target") is not null)
            .ToDictionary(
                element => element.Attribute("Id")!.Value,
                element => element.Attribute("Target")!.Value,
                StringComparer.Ordinal)
            ?? new Dictionary<string, string>(StringComparer.Ordinal);
    }

    private static string ResolvePath(string baseDirectory, string target)
    {
        if (target.StartsWith('/'))
        {
            return target.TrimStart('/');
        }
        var combined = baseDirectory.TrimEnd('/') + "/" + target;
        var parts = new List<string>();
        foreach (var segment in combined.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (segment == ".")
            {
                continue;
            }
            if (segment == "..")
            {
                if (parts.Count > 0)
                {
                    parts.RemoveAt(parts.Count - 1);
                }
                continue;
            }
            parts.Add(segment);
        }
        return string.Join("/", parts);
    }

    private static string? ReadEntry(ZipArchive archive, string name)
    {
        var entry = archive.GetEntry(name);
        if (entry is null)
        {
            return null;
        }
        using var stream = entry.Open();
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
