using System.Text;

namespace Reactifact.Knowledge;

/// <summary>A raw snapshot of one document obtained from a connector.</summary>
public sealed record RawDocument
{
    /// <summary>Connector step/source id.</summary>
    public string StepId { get; init; } = "";
    /// <summary>Stable document URI.</summary>
    public string Uri { get; init; } = "";
    /// <summary>MIME content type.</summary>
    public string ContentType { get; init; } = "text/markdown";
    /// <summary>Raw bytes.</summary>
    public byte[] Data { get; init; } = [];
    /// <summary>Arbitrary JSON-safe metadata.</summary>
    public Dictionary<string, object?> Metadata { get; init; } = new();

    /// <summary>Builds a raw document from UTF-8 text.</summary>
    public static RawDocument FromText(
        string stepId,
        string uri,
        string text,
        string title = "",
        IReadOnlyDictionary<string, object?>? metadata = null,
        string contentType = "text/markdown")
    {
        var values = metadata is null
            ? new Dictionary<string, object?>()
            : new Dictionary<string, object?>(metadata);
        if (!string.IsNullOrEmpty(title) && !values.ContainsKey("title"))
        {
            values["title"] = title;
        }
        return new RawDocument
        {
            StepId = stepId,
            Uri = uri,
            ContentType = contentType,
            Data = Encoding.UTF8.GetBytes(text),
            Metadata = values,
        };
    }
}
