using System.Text.RegularExpressions;
using Reactifact;

namespace Reactifact.KnowledgeExample;

/// <summary>Routing regexes, deterministic claim helpers and table aggregation helpers.</summary>
public static partial class KnowledgeCommon
{
    public const int ScoutLimit = 5;
    public const int FallbackTopN = 3;
    public const int ConversationLimit = 8;

    public const string GreetingText =
        "Hello! Ask about the product or any documentation question — I'll find the answer in the docs.";

    private static readonly HashSet<string> Stopwords = new(StringComparer.Ordinal)
    {
        "the", "and", "or", "of", "to", "in", "on", "for", "with", "is", "are", "was", "were",
        "a", "an", "this", "that", "what", "how", "his", "her", "its", "their", "he", "she",
        "we", "you", "they", "them", "not", "no", "yes", "but", "so", "which", "who", "about",
        "by", "at", "from", "be", "been", "being", "has", "have", "had", "do", "does", "did",
        "also", "it", "as",
    };

    private static readonly string[] Negations = ["no", "not", "never", "without", "against"];

    private static readonly string[] InterestingColumnHints = ["cost", "price", "spend", "amount", "usage", "gpu"];

    [GeneratedRegex(@"^(hello|hi|hey|good (morning|afternoon|evening))\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex GreetingRegex();

    [GeneratedRegex(@"(token|gpu|how\b|how (much|many)|why\b|what\b|cost|price|configure|install|change|authenticat|platform|method|rest|api|pay|invoic|bill\w*|monitor|alert|enable|set up|deploy|instruct|plan|error|catalog)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ResearchRegex();

    [GeneratedRegex(@"(sum|total|average|avg|mean|how much[^\n]{0,20}(cost|spend)|max|maximum|min|minimum)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CalcIntentRegex();

    [GeneratedRegex(@"[a-z]{2,}", RegexOptions.CultureInvariant)]
    private static partial Regex ClaimTokenRegex();

    [GeneratedRegex(@"[.!?]+\s+|\n+", RegexOptions.CultureInvariant)]
    private static partial Regex SentenceSplitRegex();

    /// <summary>True when the text requires documentation research.</summary>
    public static bool RequiresResearch(string text) => ResearchRegex().IsMatch(text);

    /// <summary>True when the text is a greeting.</summary>
    public static bool IsGreeting(string text) => GreetingRegex().IsMatch(text);

    /// <summary>Aggregation intent (sum/mean/max/min) or null.</summary>
    public static string? AggregateIntent(string question)
    {
        if (string.IsNullOrWhiteSpace(question))
        {
            return null;
        }
        var match = CalcIntentRegex().Match(question);
        if (!match.Success)
        {
            return null;
        }
        var token = match.Value.ToLowerInvariant();
        if (token.Contains("sum", StringComparison.Ordinal) ||
            token.Contains("total", StringComparison.Ordinal) ||
            token.Contains("cost", StringComparison.Ordinal) ||
            token.Contains("spend", StringComparison.Ordinal))
        {
            return "sum";
        }
        if (token.Contains("average", StringComparison.Ordinal) ||
            token.Contains("avg", StringComparison.Ordinal) ||
            token.Contains("mean", StringComparison.Ordinal))
        {
            return "mean";
        }
        if (token.Contains("max", StringComparison.Ordinal))
        {
            return "max";
        }
        if (token.Contains("min", StringComparison.Ordinal))
        {
            return "min";
        }
        return null;
    }

    /// <summary>Picks the most specific cost/usage column and parses its numeric values.</summary>
    public static (string? Column, IReadOnlyList<double> Values) NumericColumn(Spreadsheet sheet)
    {
        var matched = sheet.Columns.Where(column => InterestingColumnHints.Any(hint =>
            column.Contains(hint, StringComparison.OrdinalIgnoreCase))).ToArray();
        var chosen = matched.OrderByDescending(column => column.Length).FirstOrDefault()
                     ?? sheet.Columns.FirstOrDefault();
        if (chosen is null)
        {
            return (null, []);
        }
        var columnIndex = sheet.Columns.ToList().IndexOf(chosen);
        if (columnIndex < 0)
        {
            return (null, []);
        }
        var values = new List<double>();
        foreach (var row in sheet.Rows)
        {
            if (columnIndex >= row.Count)
            {
                continue;
            }
            if (double.TryParse(row[columnIndex].Trim().Replace(',', '.'),
                    System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out var value))
            {
                values.Add(value);
            }
        }
        return (chosen, values);
    }

    /// <summary>Lowercase content tokens used for claim verification.</summary>
    public static HashSet<string> ClaimTokens(string text) =>
        ClaimTokenRegex().Matches(text.ToLowerInvariant())
            .Select(match => match.Value)
            .Where(token => !Stopwords.Contains(token))
            .ToHashSet(StringComparer.Ordinal);

    /// <summary>Share of claim tokens confirmed by the source text.</summary>
    public static double TokenSupport(string claim, string source)
    {
        var claimTerms = ClaimTokens(claim);
        if (claimTerms.Count == 0)
        {
            return 0.0;
        }
        var sourceTerms = ClaimTokens(source);
        return (double)claimTerms.Count(sourceTerms.Contains) / claimTerms.Count;
    }

    /// <summary>Token similarity used to detect contradictions.</summary>
    public static double Similarity(string left, string right)
    {
        var leftTerms = ClaimTokens(left);
        var rightTerms = ClaimTokens(right);
        if (leftTerms.Count == 0 || rightTerms.Count == 0)
        {
            return 0.0;
        }
        var common = leftTerms.Count(rightTerms.Contains);
        return (double)common / Math.Min(leftTerms.Count, rightTerms.Count);
    }

    /// <summary>True when the text contains a negation keyword.</summary>
    public static bool HasNegation(string text)
    {
        var lowered = text.ToLowerInvariant();
        return Negations.Any(negation => lowered.Contains(negation, StringComparison.Ordinal));
    }

    /// <summary>Splits text into sentences.</summary>
    public static IReadOnlyList<string> SplitSentences(string text)
    {
        var sentences = SentenceSplitRegex().Split(text)
            .Select(sentence => sentence.Trim())
            .Where(sentence => sentence.Length > 0)
            .ToArray();
        return sentences.Length > 0 ? sentences : string.IsNullOrWhiteSpace(text) ? [] : [text.Trim()];
    }

    /// <summary>Caps text length at a word boundary.</summary>
    public static string TruncateAtWord(string text, int limit)
    {
        if (text.Length <= limit)
        {
            return text;
        }
        var cut = text.LastIndexOf(' ', Math.Min(limit, text.Length - 1));
        return text[..(cut > 0 ? cut : limit)].TrimEnd();
    }

    /// <summary>Previous conversation text (without the current turn).</summary>
    public static string ConversationText(IReadOnlyContext context, string currentQueryId)
    {
        var lines = new List<(string Role, string Text)>();
        foreach (var artifact in context.ListAll())
        {
            switch (artifact.Data)
            {
                case UserQuery query when artifact.Id != currentQueryId:
                    lines.Add(("user", query.Text));
                    break;
                case ChatReply reply when reply.QueryId != currentQueryId:
                    lines.Add(("assistant", reply.Text));
                    break;
                case Answer answer when answer.QueryId != currentQueryId:
                    lines.Add(("assistant", answer.Text));
                    break;
            }
        }
        var recent = lines.Skip(Math.Max(0, lines.Count - ConversationLimit)).ToArray();
        if (recent.Length == 0)
        {
            return "";
        }
        return "Conversation:\n" + string.Join("\n", recent.Select(line => $"{line.Role}: {line.Text}"));
    }

    /// <summary>True when a source ref refers to structured tabular data.</summary>
    public static bool IsStructured(SourceRef reference)
    {
        ArgumentNullException.ThrowIfNull(reference);
        if (!reference.Metadata.TryGetValue("structured", out var value) || value is null)
        {
            return false;
        }
        return value switch
        {
            bool flag => flag,
            System.Text.Json.JsonElement element when element.ValueKind == System.Text.Json.JsonValueKind.True => true,
            _ => bool.TryParse(Convert.ToString(value), out var parsed) && parsed,
        };
    }

    /// <summary>Finds the TypedDoc extracted from an Evidence artifact via provenance.</summary>
    public static TypedDoc? SourceDocOf(IReadOnlyContext context, Artifact<Evidence> evidence)
    {
        var related = context.Related(evidence.Id, Relations.ExtractedFrom);
        return related.OfType<Artifact<TypedDoc>>().FirstOrDefault()?.Data
               ?? related.Select(artifact => artifact.Data).OfType<TypedDoc>().FirstOrDefault();
    }
}
