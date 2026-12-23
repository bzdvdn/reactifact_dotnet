using System.Globalization;
using System.IO.Compression;
using System.Xml.Linq;

namespace Reactifact.Knowledge;

/// <summary>Extracts XLSX worksheets as pipe-separated sections with cell/row limits.</summary>
public sealed class XlsxExtractor : IExtractor
{
    private static readonly XNamespace SheetNs = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly XNamespace RelNs = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XNamespace PkgRelNs = "http://schemas.openxmlformats.org/package/2006/relationships";

    /// <summary>Creates an XLSX extractor.</summary>
    public XlsxExtractor(int maxCells = 200_000, int maxRows = 5_000)
    {
        MaxCells = Math.Max(1, maxCells);
        MaxRows = Math.Max(1, maxRows);
    }

    /// <summary>Maximum number of cells read across a workbook.</summary>
    public int MaxCells { get; }
    /// <summary>Maximum rows read per worksheet.</summary>
    public int MaxRows { get; }

    /// <inheritdoc />
    public ValueTask<Document> ExtractAsync(RawDocument document, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        cancellationToken.ThrowIfCancellationRequested();
        OoxmlGuard.Check(document.Data);
        using var archive = new ZipArchive(new MemoryStream(document.Data, writable: false), ZipArchiveMode.Read);
        var shared = ReadSharedStrings(archive);
        var relationships = ReadRelationships(archive, "xl/_rels/workbook.xml.rels");
        var workbookXml = ReadEntry(archive, "xl/workbook.xml")
                          ?? throw new KnowledgeException("XLSX has no xl/workbook.xml");
        var workbook = XDocument.Parse(workbookXml);
        var sheets = workbook.Descendants(SheetNs + "sheet").ToArray();
        var sections = new List<Section>();
        var totalCells = 0;
        foreach (var sheet in sheets)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var name = sheet.Attribute("name")?.Value ?? "Sheet";
            var relId = sheet.Attribute(RelNs + "id")?.Value;
            if (relId is null || !relationships.TryGetValue(relId, out var target))
            {
                continue;
            }
            var path = ResolvePath("xl", target);
            var sheetXml = ReadEntry(archive, path);
            if (sheetXml is null)
            {
                continue;
            }
            var sheetDoc = XDocument.Parse(sheetXml);
            var rows = new List<string>();
            var rowCount = 0;
            foreach (var row in sheetDoc.Descendants(SheetNs + "row"))
            {
                if (rowCount >= MaxRows)
                {
                    throw new KnowledgeException($"sheet '{name}' exceeds maxRows={MaxRows}");
                }
                rowCount++;
                var cells = new Dictionary<int, string>();
                var maxColumn = -1;
                var cellCount = 0;
                foreach (var cell in row.Elements(SheetNs + "c"))
                {
                    cellCount++;
                    var reference = cell.Attribute("r")?.Value;
                    var column = ColumnIndex(reference);
                    var value = CellValue(cell, shared);
                    cells[column] = value;
                    maxColumn = Math.Max(maxColumn, column);
                }
                totalCells += cellCount;
                if (totalCells > MaxCells)
                {
                    throw new KnowledgeException($"workbook exceeds maxCells={MaxCells}");
                }
                if (maxColumn < 0)
                {
                    continue;
                }
                var values = Enumerable.Range(0, maxColumn + 1)
                    .Select(index => cells.TryGetValue(index, out var value) ? value : "")
                    .ToArray();
                if (!values.Any(value => value.Length > 0))
                {
                    continue;
                }
                rows.Add(string.Join(" | ", values));
            }
            if (rows.Count > 0)
            {
                sections.Add(new Section(name, string.Join("\n", rows)));
            }
        }
        return ValueTask.FromResult(new Document
        {
            Uri = document.Uri,
            Title = DocumentTitle.Of(document),
            Sections = sections,
            Metadata = new Dictionary<string, object?>(document.Metadata),
        });
    }

    private static string CellValue(XElement cell, IReadOnlyList<string> shared)
    {
        var type = cell.Attribute("t")?.Value ?? "";
        var raw = cell.Element(SheetNs + "v")?.Value ?? "";
        string value;
        switch (type)
        {
            case "s":
                value = int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var index) &&
                        index >= 0 && index < shared.Count
                    ? shared[index]
                    : "";
                break;
            case "inlineStr":
                value = string.Concat(cell.Descendants(SheetNs + "t").Select(node => node.Value));
                break;
            case "b":
                value = raw == "1" ? "True" : "False";
                break;
            case "str":
            case "e":
                value = raw;
                break;
            case "d":
                value = raw;
                break;
            default:
                value = double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
                    ? FormatNumber(number)
                    : raw;
                break;
        }
        return value.Replace("\r", " ", StringComparison.Ordinal)
            .Replace("\n", " ", StringComparison.Ordinal)
            .Trim();
    }

    private static string FormatNumber(double value)
    {
        if (double.IsFinite(value) && value == Math.Truncate(value) && Math.Abs(value) < 1e15)
        {
            return ((long)value).ToString(CultureInfo.InvariantCulture);
        }
        return value.ToString("R", CultureInfo.InvariantCulture);
    }

    private static int ColumnIndex(string? reference)
    {
        if (string.IsNullOrEmpty(reference))
        {
            return 0;
        }
        var column = 0;
        foreach (var ch in reference)
        {
            if (!char.IsLetter(ch))
            {
                break;
            }
            column = column * 26 + (char.ToUpperInvariant(ch) - 'A' + 1);
        }
        return Math.Max(0, column - 1);
    }

    private static List<string> ReadSharedStrings(ZipArchive archive)
    {
        var xml = ReadEntry(archive, "xl/sharedStrings.xml");
        if (xml is null)
        {
            return [];
        }
        var doc = XDocument.Parse(xml);
        return doc.Descendants(SheetNs + "si")
            .Select(item => string.Concat(item.Descendants(SheetNs + "t").Select(node => node.Value)))
            .ToList();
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
