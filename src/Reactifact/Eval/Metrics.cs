using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Reactifact;

/// <summary>Deterministic, dependency-free evaluation metrics.</summary>
public static class Metrics
{
    /// <summary>Exact equality metric using the default equality comparer.</summary>
    public static MetricResult Exact<T>(T actual, T expected, double threshold = 1.0)
    {
        var equal = EqualityComparer<T>.Default.Equals(actual, expected);
        return Score(
            "exact_match",
            equal ? 1.0 : 0.0,
            threshold,
            equal ? null : $"expected '{expected}', got '{actual}'");
    }

    /// <summary>
    /// Compares text after optional whitespace normalization (runs of
    /// whitespace collapse to one space and leading/trailing whitespace is
    /// trimmed). Comparison is case-sensitive.
    /// </summary>
    public static MetricResult Text(
        string actual,
        string expected,
        bool normalizeWhitespace = true,
        double threshold = 1.0)
    {
        ArgumentNullException.ThrowIfNull(actual);
        ArgumentNullException.ThrowIfNull(expected);
        var left = normalizeWhitespace ? NormalizeWhitespace(actual) : actual;
        var right = normalizeWhitespace ? NormalizeWhitespace(expected) : expected;
        var equal = string.Equals(left, right, StringComparison.Ordinal);
        return Score(
            "text_match",
            equal ? 1.0 : 0.0,
            threshold,
            equal ? null : $"expected '{expected}', got '{actual}'");
    }

    /// <summary>Checks a numeric value within an absolute tolerance.</summary>
    public static MetricResult Numeric(
        double actual,
        double expected,
        double tolerance = 0.0,
        double threshold = 1.0)
    {
        if (double.IsNaN(tolerance) || double.IsInfinity(tolerance) || tolerance < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(tolerance), "tolerance must be finite and non-negative");
        }
        var difference = Math.Abs(actual - expected);
        var matched = !double.IsNaN(difference) && difference <= tolerance;
        var detail = matched
            ? null
            : string.Create(
                CultureInfo.InvariantCulture,
                $"expected {expected:R} +- {tolerance:R}, got {actual:R} (difference {difference:R})");
        return Score("numeric_match", matched ? 1.0 : 0.0, threshold, detail);
    }

    /// <summary>Checks that text contains a substring.</summary>
    public static MetricResult Contains(
        string actual,
        string expectedSubstring,
        StringComparison comparison = StringComparison.Ordinal,
        double threshold = 1.0)
    {
        ArgumentNullException.ThrowIfNull(actual);
        ArgumentNullException.ThrowIfNull(expectedSubstring);
        var found = actual.Contains(expectedSubstring, comparison);
        return Score(
            "contains",
            found ? 1.0 : 0.0,
            threshold,
            found ? null : $"expected '{actual}' to contain '{expectedSubstring}'");
    }

    /// <summary>
    /// Parses two JSON documents and returns their structural differences.
    /// Property order and insignificant whitespace are ignored, numbers are
    /// compared by numeric value (<c>1</c> equals <c>1.0</c>), arrays by index.
    /// </summary>
    /// <exception cref="JsonException">One of the strings is not valid JSON.</exception>
    public static IReadOnlyList<JsonDifference> JsonDiff(string actualJson, string expectedJson)
    {
        ArgumentNullException.ThrowIfNull(actualJson);
        ArgumentNullException.ThrowIfNull(expectedJson);
        using var actual = JsonDocument.Parse(actualJson);
        using var expected = JsonDocument.Parse(expectedJson);
        var differences = new List<JsonDifference>();
        CompareJson(actual.RootElement, expected.RootElement, "$", differences);
        return differences;
    }

    /// <summary>Returns 1 when the two JSON documents are structurally equal, otherwise 0 with the first difference.</summary>
    public static MetricResult Json(string actualJson, string expectedJson, double threshold = 1.0)
    {
        ArgumentNullException.ThrowIfNull(actualJson);
        ArgumentNullException.ThrowIfNull(expectedJson);
        IReadOnlyList<JsonDifference> differences;
        try
        {
            differences = JsonDiff(actualJson, expectedJson);
        }
        catch (JsonException ex)
        {
            return Score("json_match", 0.0, threshold, "invalid JSON: " + ex.Message);
        }
        if (differences.Count == 0)
        {
            return Score("json_match", 1.0, threshold, null);
        }
        var first = differences[0];
        var detail = differences.Count == 1
            ? $"{first.Path}: {first.Kind} (expected {first.Expected ?? "<none>"}, actual {first.Actual ?? "<none>"})"
            : $"{differences.Count} differences, first at {first.Path}: {first.Kind}";
        return Score("json_match", 0.0, threshold, detail);
    }

    /// <summary>Computes precision, recall and F1 for citation sets (set semantics, duplicates ignored).</summary>
    public static CitationScore CitationScore(
        IEnumerable<string> actual,
        IEnumerable<string> expected,
        bool ignoreCase = false)
    {
        ArgumentNullException.ThrowIfNull(actual);
        ArgumentNullException.ThrowIfNull(expected);
        var comparer = ignoreCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var actualSet = new HashSet<string>(actual, comparer);
        var expectedSet = new HashSet<string>(expected, comparer);
        var hits = actualSet.Count(expectedSet.Contains);
        var precision = actualSet.Count == 0
            ? (expectedSet.Count == 0 ? 1.0 : 0.0)
            : (double)hits / actualSet.Count;
        var recall = expectedSet.Count == 0 ? 1.0 : (double)hits / expectedSet.Count;
        var f1 = precision + recall == 0.0 ? 0.0 : 2.0 * precision * recall / (precision + recall);
        var missing = expectedSet.Where(item => !actualSet.Contains(item))
            .OrderBy(item => item, StringComparer.Ordinal).ToArray();
        var extra = actualSet.Where(item => !expectedSet.Contains(item))
            .OrderBy(item => item, StringComparer.Ordinal).ToArray();
        return new CitationScore(precision, recall, f1, missing, extra);
    }

    /// <summary>Citation F1 metric with missing/extra detail.</summary>
    public static MetricResult Citations(
        IEnumerable<string> actual,
        IEnumerable<string> expected,
        double threshold = 1.0,
        bool ignoreCase = false)
    {
        var score = CitationScore(actual, expected, ignoreCase);
        var detail = score.Missing.Count == 0 && score.Extra.Count == 0
            ? null
            : $"missing: [{string.Join(", ", score.Missing)}], extra: [{string.Join(", ", score.Extra)}]";
        return Score("citation_f1", score.F1, threshold, detail);
    }

    private static MetricResult Score(string name, double score, double threshold, string? detail)
    {
        if (double.IsNaN(threshold) || threshold < 0.0 || threshold > 1.0)
        {
            throw new ArgumentOutOfRangeException(nameof(threshold), "threshold must be between 0 and 1");
        }
        if (double.IsNaN(score) || score < 0.0 || score > 1.0)
        {
            throw new ArgumentOutOfRangeException(nameof(score), "score must be between 0 and 1");
        }
        return new MetricResult(name, score, score >= threshold, detail);
    }

    private static string NormalizeWhitespace(string text)
    {
        var builder = new StringBuilder(text.Length);
        var pendingSpace = false;
        foreach (var character in text)
        {
            if (char.IsWhiteSpace(character))
            {
                pendingSpace = builder.Length > 0;
                continue;
            }
            if (pendingSpace)
            {
                builder.Append(' ');
                pendingSpace = false;
            }
            builder.Append(character);
        }
        return builder.ToString();
    }

    private static void CompareJson(JsonElement actual, JsonElement expected, string path, List<JsonDifference> differences)
    {
        var actualKind = actual.ValueKind;
        var expectedKind = expected.ValueKind;
        if (actualKind != expectedKind)
        {
            differences.Add(new JsonDifference(path, "changed", Render(expected), Render(actual)));
            return;
        }
        switch (expectedKind)
        {
            case JsonValueKind.Object:
                var actualProperties = actual.EnumerateObject().ToDictionary(p => p.Name, p => p.Value, StringComparer.Ordinal);
                var expectedProperties = expected.EnumerateObject().ToDictionary(p => p.Name, p => p.Value, StringComparer.Ordinal);
                foreach (var name in actualProperties.Keys.Union(expectedProperties.Keys).OrderBy(key => key, StringComparer.Ordinal))
                {
                    var childPath = path + "." + name;
                    var hasActual = actualProperties.TryGetValue(name, out var actualValue);
                    var hasExpected = expectedProperties.TryGetValue(name, out var expectedValue);
                    if (!hasActual)
                    {
                        differences.Add(new JsonDifference(childPath, "missing", Render(expectedValue), null));
                    }
                    else if (!hasExpected)
                    {
                        differences.Add(new JsonDifference(childPath, "unexpected", null, Render(actualValue)));
                    }
                    else
                    {
                        CompareJson(actualValue, expectedValue, childPath, differences);
                    }
                }
                break;
            case JsonValueKind.Array:
                var actualLength = actual.GetArrayLength();
                var expectedLength = expected.GetArrayLength();
                var length = Math.Max(actualLength, expectedLength);
                for (var index = 0; index < length; index++)
                {
                    var childPath = path + "[" + index.ToString(CultureInfo.InvariantCulture) + "]";
                    if (index >= actualLength)
                    {
                        differences.Add(new JsonDifference(childPath, "missing", Render(expected[index]), null));
                    }
                    else if (index >= expectedLength)
                    {
                        differences.Add(new JsonDifference(childPath, "unexpected", null, Render(actual[index])));
                    }
                    else
                    {
                        CompareJson(actual[index], expected[index], childPath, differences);
                    }
                }
                break;
            case JsonValueKind.Number:
                if (!NumbersEqual(actual, expected))
                {
                    differences.Add(new JsonDifference(path, "changed", Render(expected), Render(actual)));
                }
                break;
            case JsonValueKind.String:
                if (!string.Equals(actual.GetString(), expected.GetString(), StringComparison.Ordinal))
                {
                    differences.Add(new JsonDifference(path, "changed", Render(expected), Render(actual)));
                }
                break;
            case JsonValueKind.True:
            case JsonValueKind.False:
                if (actual.GetBoolean() != expected.GetBoolean())
                {
                    differences.Add(new JsonDifference(path, "changed", Render(expected), Render(actual)));
                }
                break;
            case JsonValueKind.Null:
                break;
        }
    }

    private static bool NumbersEqual(JsonElement actual, JsonElement expected)
    {
        if (actual.TryGetDecimal(out var left) && expected.TryGetDecimal(out var right))
        {
            return left == right;
        }
        return actual.GetDouble().Equals(expected.GetDouble());
    }

    private static string Render(JsonElement element) => element.GetRawText();
}
