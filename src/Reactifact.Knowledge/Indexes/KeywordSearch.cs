using System.Text.RegularExpressions;

namespace Reactifact.Knowledge;

/// <summary>BM25 keyword scoring helpers.</summary>
public static partial class KeywordSearch
{
    /// <summary>Tokenizes text into lowercase word/digit tokens.</summary>
    public static IReadOnlyList<string> Tokenize(string text) =>
        TokenRegex().Matches((text ?? "").ToLowerInvariant()).Select(match => match.Value).ToArray();

    /// <summary>Computes BM25 scores for a query against tokenized documents.</summary>
    public static double[] Bm25Scores(
        IReadOnlyList<string> queryTokens,
        IReadOnlyList<IReadOnlyList<string>> documents,
        double k1 = 1.5,
        double b = 0.75)
    {
        ArgumentNullException.ThrowIfNull(queryTokens);
        ArgumentNullException.ThrowIfNull(documents);
        var count = documents.Count;
        if (count == 0 || queryTokens.Count == 0)
        {
            return new double[count];
        }
        var frequencies = new List<Dictionary<string, int>>(count);
        var lengths = new int[count];
        for (var i = 0; i < count; i++)
        {
            var map = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var token in documents[i])
            {
                map[token] = map.GetValueOrDefault(token) + 1;
            }
            frequencies.Add(map);
            lengths[i] = documents[i].Count;
        }
        var averageLength = lengths.Average();
        var uniqueTerms = queryTokens.Distinct(StringComparer.Ordinal).ToArray();
        var idf = uniqueTerms.ToDictionary(
            term => term,
            term => Math.Log((count - frequencies.Count(freq => freq.ContainsKey(term)) + 0.5) /
                             (frequencies.Count(freq => freq.ContainsKey(term)) + 0.5) + 1.0),
            StringComparer.Ordinal);
        var scores = new double[count];
        for (var i = 0; i < count; i++)
        {
            var score = 0.0;
            var normLength = averageLength > 0 ? lengths[i] / averageLength : 1.0;
            foreach (var term in uniqueTerms)
            {
                var frequency = frequencies[i].GetValueOrDefault(term);
                if (frequency == 0)
                {
                    continue;
                }
                var denominator = frequency + k1 * (1 - b + b * normLength);
                score += idf[term] * (frequency * (k1 + 1)) / denominator;
            }
            scores[i] = score;
        }
        return scores;
    }

    [GeneratedRegex(@"[a-zа-яё0-9]+")]
    private static partial Regex TokenRegex();
}
