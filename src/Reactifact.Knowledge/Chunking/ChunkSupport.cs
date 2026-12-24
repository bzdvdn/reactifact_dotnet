using System.Text;

namespace Reactifact.Knowledge;

internal static class ChunkSupport
{
    public static string SectionText(Document document, Section section)
    {
        if (string.IsNullOrEmpty(section.Body))
        {
            return "";
        }
        return string.IsNullOrEmpty(section.Heading) ? section.Body : $"# {section.Heading}\n\n{section.Body}";
    }

    public static Dictionary<string, object?> Metadata(Document document, int sectionIndex, string heading, int chunkIndex)
    {
        var metadata = new Dictionary<string, object?>
        {
            ["title"] = document.Title,
            ["heading"] = heading,
            ["section_index"] = sectionIndex,
            ["chunk_index"] = chunkIndex,
        };
        if (document.Metadata.TryGetValue("capture", out var capture))
        {
            metadata["capture"] = capture;
        }
        return metadata;
    }

    public static List<string> SplitText(string text, int maxTokens, int overlap)
    {
        var budget = maxTokens * 4;
        var overlapChars = overlap * 4;
        var paragraphs = text.Split("\n\n")
            .Where(paragraph => !string.IsNullOrWhiteSpace(paragraph))
            .ToArray();
        var chunks = new List<string>();
        if (paragraphs.Length == 0)
        {
            return chunks;
        }
        var current = new StringBuilder();
        foreach (var paragraph in paragraphs)
        {
            if (paragraph.Length > budget)
            {
                if (current.Length > 0)
                {
                    chunks.Add(current.ToString());
                    current.Clear();
                }
                chunks.AddRange(HardSplit(paragraph, budget));
                continue;
            }
            if (current.Length > 0 && current.Length + 2 + paragraph.Length > budget)
            {
                var textSoFar = current.ToString();
                chunks.Add(textSoFar);
                current.Clear();
                current.Append(Tail(textSoFar, overlapChars));
            }
            if (current.Length > 0)
            {
                current.Append("\n\n");
            }
            current.Append(paragraph);
        }
        if (current.Length > 0)
        {
            chunks.Add(current.ToString());
        }
        return chunks.Where(chunk => !string.IsNullOrWhiteSpace(chunk)).ToList();
    }

    public static List<string> SplitByChars(string text, int maxChars, int overlapChars)
    {
        var chunks = new List<string>();
        if (string.IsNullOrEmpty(text))
        {
            return chunks;
        }
        var start = 0;
        while (start < text.Length)
        {
            var length = Math.Min(maxChars, text.Length - start);
            chunks.Add(text.Substring(start, length));
            if (start + length >= text.Length)
            {
                break;
            }
            start += Math.Max(1, maxChars - overlapChars);
        }
        return chunks;
    }

    private static List<string> HardSplit(string text, int budget)
    {
        var pieces = new List<string>();
        var current = new StringBuilder();
        foreach (var word in text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            if (current.Length > 0 && current.Length + 1 + word.Length > budget)
            {
                pieces.Add(current.ToString());
                current.Clear();
            }
            if (current.Length > 0)
            {
                current.Append(' ');
            }
            current.Append(word);
        }
        if (current.Length > 0)
        {
            pieces.Add(current.ToString());
        }
        return pieces;
    }

    private static string Tail(string text, int chars)
    {
        if (chars <= 0 || text.Length <= chars)
        {
            return chars <= 0 ? "" : text;
        }
        var tail = text[^chars..];
        var space = tail.IndexOf(' ');
        return space >= 0 ? tail[(space + 1)..] : tail;
    }
}
