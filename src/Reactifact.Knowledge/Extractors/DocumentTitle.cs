namespace Reactifact.Knowledge;

/// <summary>Title helpers shared by format extractors.</summary>
public static class DocumentTitle
{
    /// <summary>Best title available before format-specific parsing.</summary>
    public static string Of(RawDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (document.Metadata.TryGetValue("title", out var title) && title is string text && !string.IsNullOrWhiteSpace(text))
        {
            return text;
        }
        var path = Uri.TryCreate(document.Uri, UriKind.Absolute, out var absolute) ? absolute.AbsolutePath : document.Uri;
        var name = Path.GetFileNameWithoutExtension(path);
        return !string.IsNullOrEmpty(name) ? name : document.Uri.Length > 0 ? document.Uri : "untitled";
    }
}
