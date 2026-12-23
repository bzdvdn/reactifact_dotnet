using System.Text.RegularExpressions;

namespace Reactifact.Masking;

/// <summary>Pattern-based detector; defaults to conservative email/SSN/IBAN/bearer/API-key patterns.</summary>
public sealed class RegexDetector : IDetector
{
    /// <summary>Default (kind, regex) patterns applied when no explicit patterns are supplied.</summary>
    public static readonly IReadOnlyList<(string Kind, string Pattern)> DefaultPatterns =
    [
        ("email", @"[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}"),
        ("us_ssn", @"\b\d{3}-\d{2}-\d{4}\b"),
        ("iban", @"\b[A-Z]{2}\d{2}[A-Z0-9]{11,30}\b"),
        ("bearer", @"\bBearer\s+[A-Za-z0-9._\-]+"),
        ("api_key", @"\b(?:sk|pk|api|token|secret)[-_][A-Za-z0-9]{16,}\b"),
    ];

    private readonly List<(string Kind, Regex Pattern)> _patterns;
    private readonly string _kind;
    private readonly int _group;

    /// <summary>Creates a regex detector.</summary>
    /// <param name="patterns">Optional (kind, regex) pairs; defaults to <see cref="DefaultPatterns"/>.</param>
    /// <param name="kind">Optional forced kind for every pattern.</param>
    /// <param name="group">Capture group used instead of the whole match (default 0).</param>
    /// <param name="name">Detector name (default <c>regex</c>).</param>
    public RegexDetector(
        IEnumerable<(string Kind, string Pattern)>? patterns = null,
        string kind = "",
        int group = 0,
        string name = "regex")
    {
        _kind = kind;
        _group = group;
        Name = name;
        var pairs = (patterns ?? DefaultPatterns).ToArray();
        if (pairs.Length == 0)
        {
            throw new ArgumentException("RegexDetector needs at least one pattern", nameof(patterns));
        }
        _patterns = [];
        foreach (var (label, pattern) in pairs)
        {
            var options = RegexOptions.CultureInvariant;
            var raw = pattern;
            if (raw.StartsWith("(?i)", StringComparison.Ordinal))
            {
                options |= RegexOptions.IgnoreCase;
                raw = raw[4..];
            }
            _patterns.Add((label, new Regex(raw, options)));
        }
    }

    /// <inheritdoc />
    public string Name { get; }

    /// <inheritdoc />
    public IEnumerable<MaskSpan> Find(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        foreach (var (label, pattern) in _patterns)
        {
            var kind = string.IsNullOrEmpty(_kind) ? label : _kind;
            foreach (Match match in pattern.Matches(text))
            {
                if (!match.Success || _group < 0 || _group >= match.Groups.Count)
                {
                    continue;
                }
                var group = match.Groups[_group];
                if (group.Length == 0)
                {
                    continue;
                }
                yield return new MaskSpan(group.Index, group.Index + group.Length, group.Value, kind);
            }
        }
    }
}
