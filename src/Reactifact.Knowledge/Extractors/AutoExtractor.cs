namespace Reactifact.Knowledge;

/// <summary>Dispatches to a built-in extractor by content type, then URI suffix.</summary>
public sealed class AutoExtractor : IExtractor
{
    /// <inheritdoc />
    public ValueTask<Document> ExtractAsync(RawDocument document, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        var contentType = document.ContentType.Split(';', 2)[0].Trim().ToLowerInvariant();
        var suffix = Path.GetExtension(document.Uri).ToLowerInvariant();
        IExtractor extractor;
        if (contentType is "text/markdown" or "text/plain" or "text/x-markdown" ||
            (contentType.Length == 0 && suffix is ".md" or ".markdown" or ".txt"))
        {
            extractor = new MarkdownExtractor();
        }
        else if (contentType is "text/html" or "application/xhtml+xml" || suffix is ".html" or ".htm")
        {
            extractor = new HtmlExtractor();
        }
        else if (contentType is "text/csv" or "application/csv" || suffix == ".csv")
        {
            extractor = new CsvExtractor();
        }
        else if (contentType is "application/json" or "text/json" ||
                 contentType.EndsWith("+json", StringComparison.Ordinal) || suffix == ".json")
        {
            extractor = new JsonExtractor();
        }
        else if (contentType == "application/pdf" || suffix == ".pdf")
        {
            extractor = new PdfExtractor();
        }
        else if (contentType == "application/vnd.openxmlformats-officedocument.wordprocessingml.document" ||
                 suffix == ".docx")
        {
            extractor = new DocxExtractor();
        }
        else if (contentType is "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet" or
                 "application/vnd.ms-excel.sheet.macroEnabled.12" ||
                 suffix is ".xlsx" or ".xlsm")
        {
            extractor = new XlsxExtractor();
        }
        else if (contentType == "application/vnd.openxmlformats-officedocument.presentationml.presentation" ||
                 suffix == ".pptx")
        {
            extractor = new PptxExtractor();
        }
        else if (contentType is "application/xml" or "text/xml" || suffix == ".xml" ||
                 (contentType.EndsWith("+xml", StringComparison.Ordinal) && !contentType.StartsWith("image/", StringComparison.Ordinal)))
        {
            extractor = new XmlExtractor();
        }
        else
        {
            throw new ConfigException(
                $"unsupported content type '{document.ContentType}' for '{document.Uri}'; pass an explicit extractor");
        }
        return extractor.ExtractAsync(document, cancellationToken);
    }
}
