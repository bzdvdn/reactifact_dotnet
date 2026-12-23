using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace Reactifact.Knowledge;

/// <summary>Flattens XML into path-addressed sections with entity expansion disabled.</summary>
public sealed class XmlExtractor : IExtractor
{
    /// <summary>Creates an XML extractor.</summary>
    public XmlExtractor(int maxNodes = 20_000, int maxDepth = 64)
    {
        MaxNodes = Math.Max(1, maxNodes);
        MaxDepth = Math.Max(1, maxDepth);
    }

    /// <summary>Maximum visited elements.</summary>
    public int MaxNodes { get; }
    /// <summary>Maximum element depth.</summary>
    public int MaxDepth { get; }

    /// <inheritdoc />
    public ValueTask<Document> ExtractAsync(RawDocument document, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        cancellationToken.ThrowIfCancellationRequested();
        XDocument parsed;
        try
        {
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersInDocument = 64 * 1024 * 1024,
            };
            using var stream = new MemoryStream(document.Data);
            using var reader = XmlReader.Create(stream, settings);
            parsed = XDocument.Load(reader, LoadOptions.None);
        }
        catch (Exception ex) when (ex is XmlException or InvalidOperationException)
        {
            throw new PipelineException($"malformed XML in '{document.Uri}': {ex.Message}", ex);
        }
        var root = parsed.Root ?? throw new PipelineException($"malformed XML in '{document.Uri}': no root element");
        var title = DocumentTitle.Of(document);
        var nodes = 0;
        var sections = new List<Section>();
        void Walk(XElement element, string path, int depth, List<string> output)
        {
            nodes++;
            if (nodes > MaxNodes)
            {
                throw new PipelineException($"XML exceeds maxNodes={MaxNodes}");
            }
            if (depth > MaxDepth)
            {
                throw new PipelineException($"XML exceeds maxDepth={MaxDepth}");
            }
            var text = (element.Value ?? "").Trim();
            if (text.Length > 0 && !element.HasElements)
            {
                output.Add($"{path}: {text}");
            }
            foreach (var attribute in element.Attributes())
            {
                output.Add($"{path}@{attribute.Name.LocalName}: {attribute.Value}");
            }
            foreach (var child in element.Elements())
            {
                Walk(child, $"{path}/{child.Name.LocalName}", depth + 1, output);
            }
        }
        var children = root.Elements().ToList();
        if (children.Count == 0)
        {
            var body = new List<string>();
            Walk(root, root.Name.LocalName, 0, body);
            sections.Add(new Section(root.Name.LocalName, string.Join("\n", body)));
        }
        else
        {
            var seen = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var child in children)
            {
                var tag = child.Name.LocalName;
                seen[tag] = seen.GetValueOrDefault(tag) + 1;
                var suffix = seen[tag] == 1 ? "" : $"[{seen[tag]}]";
                var body = new List<string>();
                Walk(child, $"{root.Name.LocalName}/{tag}{suffix}", 1, body);
                sections.Add(new Section($"{tag}{suffix}", string.Join("\n", body)));
            }
        }
        return ValueTask.FromResult(new Document
        {
            Uri = document.Uri,
            Title = title,
            Sections = sections,
            Metadata = new Dictionary<string, object?>(document.Metadata),
        });
    }
}
