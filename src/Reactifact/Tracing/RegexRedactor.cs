using System.Text.RegularExpressions;

namespace Reactifact;

/// <summary>
/// Pattern-based trace redactor with conservative defaults: email, US SSN,
/// IBAN, bearer tokens and <c>sk-…</c>-style API keys.
/// </summary>
public sealed class RegexRedactor : IRedactor
{
    /// <summary>Default (name, regex) patterns applied in order.</summary>
    public static readonly IReadOnlyList<(string Name, string Pattern)> DefaultPatterns =
    [
        ("email", @"[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}"),
        ("us_ssn", @"\b\d{3}-\d{2}-\d{4}\b"),
        ("iban", @"\b[A-Z]{2}\d{2}[A-Z0-9]{11,30}\b"),
        ("bearer", @"\bBearer\s+[A-Za-z0-9._\-]+"),
        ("api_key", @"\b(?:sk|pk|api|token|secret)[-_][A-Za-z0-9]{16,}\b"),
    ];

    private readonly List<(string Name, Regex Pattern)> _patterns;
    private readonly string _replacement;

    /// <summary>Creates a regex redactor.</summary>
    /// <param name="patterns">Optional (name, regex) patterns; defaults to <see cref="DefaultPatterns"/>.</param>
    /// <param name="replacement">Replacement template using <c>{name}</c> (default <c>[REDACTED:{name}]</c>).</param>
    public RegexRedactor(
        IEnumerable<(string Name, string Pattern)>? patterns = null,
        string replacement = "[REDACTED:{name}]")
    {
        _replacement = replacement;
        var pairs = (patterns ?? DefaultPatterns).ToArray();
        _patterns = [];
        foreach (var (name, pattern) in pairs)
        {
            var options = RegexOptions.CultureInvariant;
            var raw = pattern;
            if (raw.StartsWith("(?i)", StringComparison.Ordinal))
            {
                options |= RegexOptions.IgnoreCase;
                raw = raw[4..];
            }
            _patterns.Add((name, new Regex(raw, options)));
        }
    }

    /// <inheritdoc />
    public string Redact(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var result = text;
        foreach (var (name, pattern) in _patterns)
        {
            result = pattern.Replace(result, _replacement.Replace("{name}", name, StringComparison.Ordinal));
        }
        return result;
    }
}
