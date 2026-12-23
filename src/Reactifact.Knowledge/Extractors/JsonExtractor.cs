using System.Text;
using System.Text.Json;

namespace Reactifact.Knowledge;

/// <summary>Turns JSON into heading/body sections without flattening structure.</summary>
public sealed class JsonExtractor : IExtractor
{
    /// <inheritdoc />
    public ValueTask<Document> ExtractAsync(RawDocument document, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        cancellationToken.ThrowIfCancellationRequested();
        using var json = JsonDocument.Parse(Encoding.UTF8.GetString(document.Data));
        var title = DocumentTitle.Of(document);
        var sections = Sections(json.RootElement, title);
        return ValueTask.FromResult(new Document
        {
            Uri = document.Uri,
            Title = title,
            Sections = sections,
            Metadata = new Dictionary<string, object?>(document.Metadata),
        });
    }

    private static List<Section> Sections(JsonElement value, string title)
    {
        if (value.ValueKind == JsonValueKind.Object)
        {
            return value.EnumerateObject()
                .Select(property => new Section(property.Name, Body(property.Value)))
                .ToList();
        }
        if (value.ValueKind == JsonValueKind.Array)
        {
            var sections = new List<Section>();
            var index = 0;
            foreach (var item in value.EnumerateArray())
            {
                var heading = "";
                if (item.ValueKind == JsonValueKind.Object)
                {
                    foreach (var key in new[] { "title", "name", "id" })
                    {
                        if (item.TryGetProperty(key, out var field) && field.ValueKind == JsonValueKind.String)
                        {
                            heading = field.GetString() ?? "";
                            if (heading.Length > 0)
                            {
                                break;
                            }
                        }
                    }
                }
                sections.Add(new Section(heading.Length > 0 ? heading : $"{title}[{index}]", Body(item)));
                index++;
            }
            return sections;
        }
        return [new Section(title, Body(value))];
    }

    private static string Body(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString() ?? "",
        _ => JsonSerializer.Serialize(value, new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        }),
    };
}
