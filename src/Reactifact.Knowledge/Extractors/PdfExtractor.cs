using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace Reactifact.Knowledge;

/// <summary>
/// Extracts page text from PDF files using a dependency-free parser for common
/// content streams (FlateDecode, literal/hex strings, Tj/TJ/Td/T* operators).
/// Complex encodings, OCR, encryption and scanned PDFs are not supported.
/// </summary>
public sealed partial class PdfExtractor : IExtractor
{
    // Protects against decompression bombs in untrusted PDFs.
    private const int MaxDecodedStreamBytes = 8 * 1024 * 1024;

    private sealed record PdfObject(int Number, string Dictionary, byte[]? Stream);

    /// <inheritdoc />
    public ValueTask<Document> ExtractAsync(RawDocument document, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        cancellationToken.ThrowIfCancellationRequested();
        if (document.Data.Length == 0)
        {
            throw new KnowledgeException("PDF document is empty");
        }
        var raw = Encoding.Latin1.GetString(document.Data);
        if (!raw.Contains("%PDF-", StringComparison.Ordinal))
        {
            throw new KnowledgeException("not a valid PDF document");
        }
        var objects = ParseObjects(document.Data, raw);
        var pageNumbers = ReadPageOrder(objects);
        var sections = new List<Section>();
        var pageIndex = 0;
        foreach (var pageNumber in pageNumbers)
        {
            cancellationToken.ThrowIfCancellationRequested();
            pageIndex++;
            var page = objects[pageNumber];
            var contentNumbers = ContentReferences(page.Dictionary, objects);
            var text = new StringBuilder();
            foreach (var contentNumber in contentNumbers)
            {
                if (!objects.TryGetValue(contentNumber, out var content) || content.Stream is null)
                {
                    continue;
                }
                var decoded = DecodeStream(content);
                if (decoded is null)
                {
                    continue;
                }
                text.Append(ExtractText(Encoding.Latin1.GetString(decoded)));
                text.Append('\n');
            }
            sections.Add(new Section($"Page {pageIndex}", NormalizeText(text.ToString())));
        }
        var title = ReadDeclaredTitle(raw);
        return ValueTask.FromResult(new Document
        {
            Uri = document.Uri,
            Title = !string.IsNullOrWhiteSpace(title) ? title : DocumentTitle.Of(document),
            Sections = sections,
            Metadata = new Dictionary<string, object?>(document.Metadata),
        });
    }

    private static Dictionary<int, PdfObject> ParseObjects(byte[] data, string raw)
    {
        var objects = new Dictionary<int, PdfObject>();
        var search = 0;
        while (search < raw.Length)
        {
            var match = ObjectHeader().Match(raw, search);
            if (!match.Success)
            {
                break;
            }
            var number = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
            var bodyStart = match.Index + match.Length;
            var endObj = raw.IndexOf("endobj", bodyStart, StringComparison.Ordinal);
            if (endObj < 0)
            {
                break;
            }
            var streamKeyword = raw.IndexOf("stream", bodyStart, StringComparison.Ordinal);
            if (streamKeyword >= 0 && streamKeyword < endObj)
            {
                var dictionary = raw[bodyStart..streamKeyword];
                var dataStart = streamKeyword + "stream".Length;
                if (dataStart < raw.Length && raw[dataStart] == '\r')
                {
                    dataStart++;
                }
                if (dataStart < raw.Length && raw[dataStart] == '\n')
                {
                    dataStart++;
                }
                var length = ParseDirectLength(dictionary);
                int dataEnd;
                if (length is { } declared && declared >= 0 && dataStart + declared <= raw.Length)
                {
                    dataEnd = dataStart + declared;
                }
                else
                {
                    dataEnd = raw.IndexOf("endstream", dataStart, StringComparison.Ordinal);
                    if (dataEnd < 0)
                    {
                        dataEnd = endObj;
                    }
                }
                var stream = new byte[Math.Max(0, dataEnd - dataStart)];
                Buffer.BlockCopy(data, dataStart, stream, 0, stream.Length);
                objects[number] = new PdfObject(number, dictionary, stream);
                var afterStream = raw.IndexOf("endstream", dataEnd, StringComparison.Ordinal);
                search = afterStream >= 0
                    ? NextAfter(raw, afterStream, "endobj")
                    : endObj + 6;
            }
            else
            {
                objects[number] = new PdfObject(number, raw[bodyStart..endObj], null);
                search = endObj + 6;
            }
        }
        return objects;
    }

    private static int NextAfter(string text, int start, string token)
    {
        var index = text.IndexOf(token, start, StringComparison.Ordinal);
        return index < 0 ? text.Length : index + token.Length;
    }

    private static int? ParseDirectLength(string dictionary)
    {
        var match = LengthRegex().Match(dictionary);
        if (!match.Success)
        {
            return null;
        }
        if (match.Groups[2].Success)
        {
            return null;
        }
        return int.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var length)
            ? length
            : null;
    }

    private static List<int> ReadPageOrder(Dictionary<int, PdfObject> objects)
    {
        var pages = new List<int>();
        var visited = new HashSet<int>();
        var catalog = objects.Values.FirstOrDefault(item => TypeRegex("Catalog").IsMatch(item.Dictionary));
        if (catalog is not null)
        {
            var pagesRef = PagesRefRegex().Match(catalog.Dictionary);
            if (pagesRef.Success && int.TryParse(pagesRef.Groups[1].Value, out var root))
            {
                Visit(root, objects, visited, pages);
            }
        }
        if (pages.Count == 0)
        {
            pages.AddRange(objects.Values
                .Where(item => TypeRegex("Page").IsMatch(item.Dictionary))
                .Select(item => item.Number)
                .OrderBy(number => number));
        }
        return pages;
    }

    private static void Visit(int number, Dictionary<int, PdfObject> objects, HashSet<int> visited, List<int> pages)
    {
        // Iterative DFS avoids stack overflow on deeply nested or malformed page trees.
        var stack = new Stack<int>();
        stack.Push(number);
        while (stack.Count > 0)
        {
            var current = stack.Pop();
            if (!visited.Add(current) || !objects.TryGetValue(current, out var item))
            {
                continue;
            }
            if (TypeRegex("Pages").IsMatch(item.Dictionary))
            {
                var kids = KidsRegex().Match(item.Dictionary);
                if (kids.Success)
                {
                    var references = RefRegex().Matches(kids.Groups[1].Value);
                    for (var i = references.Count - 1; i >= 0; i--)
                    {
                        if (int.TryParse(references[i].Groups[1].Value, out var child))
                        {
                            stack.Push(child);
                        }
                    }
                }
                continue;
            }
            if (TypeRegex("Page").IsMatch(item.Dictionary))
            {
                pages.Add(current);
            }
        }
    }

    private static List<int> ContentReferences(string pageDictionary, Dictionary<int, PdfObject> objects)
    {
        var result = new List<int>();
        var array = ContentsArrayRegex().Match(pageDictionary);
        if (array.Success)
        {
            foreach (Match reference in RefRegex().Matches(array.Groups[1].Value))
            {
                if (int.TryParse(reference.Groups[1].Value, out var number))
                {
                    result.Add(number);
                }
            }
            return result;
        }
        var single = ContentsRefRegex().Match(pageDictionary);
        if (single.Success && int.TryParse(single.Groups[1].Value, out var content))
        {
            result.Add(content);
        }
        return result;
    }

    private static byte[]? DecodeStream(PdfObject item)
    {
        if (item.Stream is null)
        {
            return null;
        }
        if (item.Dictionary.Contains("/Subtype /Image", StringComparison.Ordinal) ||
            item.Dictionary.Contains("/Subtype/Image", StringComparison.Ordinal))
        {
            return null;
        }
        if (FilterRegex().IsMatch(item.Dictionary))
        {
            try
            {
                using var input = new MemoryStream(item.Stream, writable: false);
                using var zlib = new ZLibStream(input, CompressionMode.Decompress);
                using var output = new MemoryStream();
                var buffer = new byte[16 * 1024];
                int read;
                while ((read = zlib.Read(buffer, 0, buffer.Length)) > 0)
                {
                    if (output.Length + read > MaxDecodedStreamBytes)
                    {
                        return null;
                    }
                    output.Write(buffer, 0, read);
                }
                return output.ToArray();
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException)
            {
                return null;
            }
        }
        return item.Stream;
    }

    private static string ExtractText(string content)
    {
        var builder = new StringBuilder();
        var operands = new List<object?>();
        var arrays = new Stack<List<object?>>();
        var index = 0;
        while (index < content.Length)
        {
            var ch = content[index];
            if (char.IsWhiteSpace(ch))
            {
                index++;
                continue;
            }
            if (ch == '%')
            {
                while (index < content.Length && content[index] != '\n' && content[index] != '\r')
                {
                    index++;
                }
                continue;
            }
            if (ch == '(')
            {
                var value = ReadLiteralString(content, ref index);
                Push(value);
                continue;
            }
            if (ch == '<')
            {
                if (index + 1 < content.Length && content[index + 1] == '<')
                {
                    index += 2;
                    continue;
                }
                index++;
                var start = index;
                while (index < content.Length && content[index] != '>')
                {
                    index++;
                }
                var hex = content[start..index];
                index = Math.Min(content.Length, index + 1);
                Push(DecodeHexString(hex));
                continue;
            }
            if (ch == '>')
            {
                index += index + 1 < content.Length && content[index + 1] == '>' ? 2 : 1;
                continue;
            }
            if (ch == '[')
            {
                arrays.Push([]);
                index++;
                continue;
            }
            if (ch == ']')
            {
                index++;
                if (arrays.Count > 0)
                {
                    var items = arrays.Pop();
                    Push(items);
                }
                continue;
            }
            if (ch == '/')
            {
                index++;
                var start = index;
                while (index < content.Length && !IsDelimiter(content[index]))
                {
                    index++;
                }
                Push("/" + content[start..index]);
                continue;
            }
            if (ch is '+' or '-' or '.' || char.IsDigit(ch))
            {
                var start = index;
                index++;
                while (index < content.Length && (char.IsDigit(content[index]) || content[index] is '.' or '-' or '+' or 'e' or 'E'))
                {
                    index++;
                }
                if (double.TryParse(content[start..index], NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
                {
                    Push(number);
                }
                continue;
            }
            var operatorStart = index;
            while (index < content.Length && !IsDelimiter(content[index]))
            {
                index++;
            }
            if (index == operatorStart)
            {
                index++;
                continue;
            }
            var op = content[operatorStart..index];
            ApplyOperator(op, operands, builder);
            operands.Clear();
        }
        return builder.ToString();

        void Push(object? value)
        {
            if (arrays.Count > 0)
            {
                arrays.Peek().Add(value);
            }
            else
            {
                operands.Add(value);
            }
        }
    }

    private static void ApplyOperator(string op, List<object?> operands, StringBuilder builder)
    {
        switch (op)
        {
            case "Tj":
            case "'":
            case "\"":
                if (op is "'" or "\"")
                {
                    builder.Append('\n');
                }
                if (operands.Count > 0 && operands[^1] is string text)
                {
                    builder.Append(text);
                }
                break;
            case "TJ":
                if (operands.Count > 0 && operands[^1] is List<object?> items)
                {
                    foreach (var item in items)
                    {
                        if (item is string part)
                        {
                            builder.Append(part);
                        }
                        else if (item is double adjustment && adjustment <= -120)
                        {
                            builder.Append(' ');
                        }
                    }
                }
                break;
            case "Td":
            case "TD":
                if (operands.Count >= 2 && operands[^1] is double y && operands[^2] is double x)
                {
                    if (Math.Abs(y) > 0.001)
                    {
                        builder.Append('\n');
                    }
                    else if (x > 0.001)
                    {
                        builder.Append(' ');
                    }
                }
                break;
            case "T*":
            case "ET":
                builder.Append('\n');
                break;
            default:
                break;
        }
    }

    private static string ReadLiteralString(string text, ref int index)
    {
        index++;
        var bytes = new List<byte>();
        var depth = 1;
        while (index < text.Length)
        {
            var ch = text[index++];
            if (ch == '\\')
            {
                if (index >= text.Length)
                {
                    break;
                }
                var next = text[index++];
                switch (next)
                {
                    case 'n': bytes.Add((byte)'\n'); break;
                    case 'r': bytes.Add((byte)'\r'); break;
                    case 't': bytes.Add((byte)'\t'); break;
                    case 'b': bytes.Add((byte)'\b'); break;
                    case 'f': bytes.Add((byte)'\f'); break;
                    case '(': bytes.Add((byte)'('); break;
                    case ')': bytes.Add((byte)')'); break;
                    case '\\': bytes.Add((byte)'\\'); break;
                    case '\r':
                        if (index < text.Length && text[index] == '\n')
                        {
                            index++;
                        }
                        break;
                    case '\n':
                        break;
                    default:
                        if (next is >= '0' and <= '7')
                        {
                            var value = next - '0';
                            for (var digit = 0; digit < 2 && index < text.Length && text[index] is >= '0' and <= '7'; digit++)
                            {
                                value = value * 8 + (text[index++] - '0');
                            }
                            bytes.Add((byte)value);
                        }
                        else
                        {
                            bytes.Add((byte)next);
                        }
                        break;
                }
                continue;
            }
            if (ch == '(')
            {
                depth++;
                bytes.Add((byte)ch);
                continue;
            }
            if (ch == ')')
            {
                depth--;
                if (depth == 0)
                {
                    break;
                }
                bytes.Add((byte)ch);
                continue;
            }
            if (ch <= 255)
            {
                bytes.Add((byte)ch);
            }
        }
        return DecodePdfBytes(bytes.ToArray());
    }

    private static string DecodeHexString(string hex)
    {
        var digits = new string(hex.Where(Uri.IsHexDigit).ToArray());
        if (digits.Length % 2 == 1)
        {
            digits += "0";
        }
        var bytes = new byte[digits.Length / 2];
        for (var i = 0; i < bytes.Length; i++)
        {
            bytes[i] = byte.Parse(digits.AsSpan(i * 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        }
        return DecodePdfBytes(bytes);
    }

    private static string DecodePdfBytes(byte[] bytes)
    {
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
        {
            return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
        }
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
        {
            return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        }
        return Encoding.Latin1.GetString(bytes);
    }

    private static string? ReadDeclaredTitle(string raw)
    {
        var match = TitleRegex().Match(raw);
        if (!match.Success)
        {
            return null;
        }
        var value = match.Groups[1].Value;
        if (value.StartsWith('('))
        {
            var index = 0;
            var decoded = ReadLiteralString(value, ref index);
            return decoded.Trim();
        }
        if (value.StartsWith('<'))
        {
            return DecodeHexString(value[1..^1]).Trim();
        }
        return null;
    }

    private static string NormalizeText(string text)
    {
        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n')
            .Split('\n')
            .Select(line => line.Trim())
            .ToList();
        var output = new List<string>();
        foreach (var line in lines)
        {
            if (line.Length == 0 && (output.Count == 0 || output[^1].Length == 0))
            {
                continue;
            }
            output.Add(line);
        }
        while (output.Count > 0 && output[^1].Length == 0)
        {
            output.RemoveAt(output.Count - 1);
        }
        return string.Join("\n", output);
    }

    private static bool IsDelimiter(char ch) =>
        char.IsWhiteSpace(ch) || ch is '(' or ')' or '<' or '>' or '[' or ']' or '{' or '}' or '/' or '%';

    private static Regex TypeRegex(string type) =>
        new($@"/Type\s*/{type}\b", RegexOptions.CultureInvariant);

    [GeneratedRegex(@"(?m)(\d+)\s+(\d+)\s+obj\b", RegexOptions.CultureInvariant)]
    private static partial Regex ObjectHeader();

    [GeneratedRegex(@"/Length\s+(\d+)(?:\s+(\d+)\s+R)?", RegexOptions.CultureInvariant)]
    private static partial Regex LengthRegex();

    [GeneratedRegex(@"/Pages\s+(\d+)\s+\d+\s+R", RegexOptions.CultureInvariant)]
    private static partial Regex PagesRefRegex();

    [GeneratedRegex(@"/Kids\s*\[(.*?)\]", RegexOptions.CultureInvariant | RegexOptions.Singleline)]
    private static partial Regex KidsRegex();

    [GeneratedRegex(@"(\d+)\s+\d+\s+R", RegexOptions.CultureInvariant)]
    private static partial Regex RefRegex();

    [GeneratedRegex(@"/Contents\s*\[(.*?)\]", RegexOptions.CultureInvariant | RegexOptions.Singleline)]
    private static partial Regex ContentsArrayRegex();

    [GeneratedRegex(@"/Contents\s+(\d+)\s+\d+\s+R", RegexOptions.CultureInvariant)]
    private static partial Regex ContentsRefRegex();

    [GeneratedRegex(@"/Filter\s*(?:\[[^\]]*FlateDecode[^\]]*\]|/FlateDecode|/Fl\b)", RegexOptions.CultureInvariant)]
    private static partial Regex FilterRegex();

    [GeneratedRegex(@"/Title\s*(\((?:\\.|[^\\)])*\)|<[0-9A-Fa-f\s]+>)", RegexOptions.CultureInvariant)]
    private static partial Regex TitleRegex();
}
