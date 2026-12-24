using System.Text.Json;
namespace Reactifact.A2A;
/// <summary>One content unit of an A2A message or artifact (text, file or data).</summary>
public sealed record A2APart
{
    /// <summary>Part kind: text, file or data.</summary>
    public string Kind { get; init; } = "text";
    /// <summary>Text payload.</summary>
    public string? Text { get; init; }
    /// <summary>Structured data payload.</summary>
    public object? Data { get; init; }
    /// <summary>File URL.</summary>
    public string? Url { get; init; }
    /// <summary>Base64 raw file bytes.</summary>
    public string? Raw { get; init; }
    /// <summary>MIME type.</summary>
    public string? MediaType { get; init; }
    /// <summary>Original filename.</summary>
    public string? Filename { get; init; }
    /// <summary>Optional metadata.</summary>
    public IReadOnlyDictionary<string, object?> Metadata { get; init; } = new Dictionary<string, object?>();
    /// <summary>Creates a text part.</summary>
    public static A2APart TextPart(string text) => new() { Kind = "text", Text = text };
    /// <summary>Creates a data part.</summary>
    public static A2APart DataPart(object? data) => new() { Kind = "data", Data = data, MediaType = "application/json" };
    /// <summary>Best-effort text (JSON for data parts).</summary>
    public string AsText() => Kind switch
    {
        "text" => Text ?? "",
        "data" => JsonSerializer.Serialize(Data, JsonDefaults.Options),
        _ => Text ?? "",
    };
}
