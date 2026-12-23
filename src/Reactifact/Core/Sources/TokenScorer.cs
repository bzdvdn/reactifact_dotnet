using System.Text.RegularExpressions;

namespace Reactifact;

/// <summary>Deterministic keyword-overlap scorer used by simple sources.</summary>
public static class TokenScorer
{
    /// <summary>Share of query terms (2+ alphanumeric chars) present in the text.</summary>
    public static double Score(string text, string query)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(query);
        var words = Matches(text).ToHashSet(StringComparer.Ordinal);
        var terms = Matches(query).Where(term => !term.All(char.IsDigit)).Distinct(StringComparer.Ordinal).ToArray();
        if (terms.Length == 0)
        {
            return 0.0;
        }
        return (double)terms.Count(words.Contains) / terms.Length;
    }

    private static IEnumerable<string> Matches(string text) =>
        Regex.Matches(text.ToLowerInvariant(), @"\w{2,}")
            .Select(match => match.Value);
}
