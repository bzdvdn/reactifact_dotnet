using System.Text.RegularExpressions;

namespace Reactifact.Masking;

/// <summary>Exact-term detector over normalized word n-grams, with optional readable aliases.</summary>
public sealed partial class DictionaryDetector : IDetector
{
    private readonly Dictionary<string, Entry> _terms = new(StringComparer.Ordinal);
    private string? _failed;

    /// <summary>Creates a dictionary detector over terms or term-to-alias mappings.</summary>
    /// <param name="terms">Terms to detect.</param>
    /// <param name="kind">Detected kind (default <c>term</c>).</param>
    /// <param name="maxWords">Maximum words in one term (default 4).</param>
    /// <param name="maxTerms">Maximum number of terms (default 250 000).</param>
    /// <param name="maxTermBytes">Maximum UTF-8 byte length of a term (default 256).</param>
    /// <param name="name">Detector name (default <c>dictionary</c>).</param>
    public DictionaryDetector(
        IEnumerable<KeyValuePair<string, string>>? terms = null,
        string kind = "term",
        int maxWords = 4,
        int maxTerms = 250_000,
        int maxTermBytes = 256,
        string name = "dictionary")
    {
        if (maxWords < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(maxWords), "maxWords must be positive");
        }
        if (maxTerms < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(maxTerms), "maxTerms must be positive");
        }
        Kind = kind;
        MaxWords = maxWords;
        MaxTerms = maxTerms;
        MaxTermBytes = maxTermBytes;
        Name = name;
        if (terms is not null)
        {
            Extend(terms);
        }
    }

    /// <summary>Creates a dictionary detector over plain terms.</summary>
    public DictionaryDetector(
        IEnumerable<string> terms,
        string kind = "term",
        int maxWords = 4)
        : this(terms.Select(term => new KeyValuePair<string, string>(term, "")), kind, maxWords)
    {
    }

    /// <inheritdoc />
    public string Name { get; }

    /// <summary>Detected kind.</summary>
    public string Kind { get; }

    /// <summary>Maximum words per term.</summary>
    public int MaxWords { get; }

    /// <summary>Maximum number of terms.</summary>
    public int MaxTerms { get; }

    /// <summary>Maximum UTF-8 byte size of one term.</summary>
    public int MaxTermBytes { get; }

    /// <summary>Number of loaded terms.</summary>
    public int Count => _terms.Count;

    /// <summary>Adds terms; existing normalized keys win. A failure poisons the detector.</summary>
    public void Extend(IEnumerable<KeyValuePair<string, string>> terms)
    {
        ArgumentNullException.ThrowIfNull(terms);
        EnsureNotFailed();
        var added = new List<string>();
        try
        {
            foreach (var pair in terms)
            {
                var entry = PrepareEntry(pair.Key, pair.Value);
                if (entry is null || _terms.ContainsKey(entry.Value.Key))
                {
                    continue;
                }
                if (_terms.Count >= MaxTerms)
                {
                    throw new MaskLimitExceededException("terms", MaxTerms);
                }
                _terms[entry.Value.Key] = entry.Value.Term;
                added.Add(entry.Value.Key);
            }
        }
        catch (Exception ex)
        {
            foreach (var key in added)
            {
                _terms.Remove(key);
            }
            _failed = $"{ex.GetType().Name}: {ex.Message}";
            throw;
        }
    }

    /// <summary>Adds plain terms; existing normalized keys win.</summary>
    public void Extend(IEnumerable<string> terms) =>
        Extend(terms.Select(term => new KeyValuePair<string, string>(term, "")));

    /// <inheritdoc />
    public IEnumerable<MaskSpan> Find(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        EnsureNotFailed();
        var words = WordPattern().Matches(text)
            .Select(match => (Word: match.Value.ToLowerInvariant(), Start: match.Index,
                End: match.Index + match.Length))
            .ToArray();
        if (words.Length == 0)
        {
            yield break;
        }
        var found = new List<MaskSpan>();
        for (var index = 0; index < words.Length; index++)
        {
            var limit = Math.Min(MaxWords, words.Length - index);
            for (var size = 1; size <= limit; size++)
            {
                var key = string.Join(' ', words.Skip(index).Take(size).Select(word => word.Word));
                if (_terms.TryGetValue(key, out var term))
                {
                    found.Add(new MaskSpan(words[index].Start, words[index + size - 1].End,
                        term.Value, Kind, term.Label));
                }
            }
        }
        foreach (var span in found.OrderBy(span => span.Start).ThenBy(span => span.End))
        {
            yield return span;
        }
    }

    private (string Key, Entry Term)? PrepareEntry(string value, string alias)
    {
        var term = value.Trim();
        if (term.Length == 0)
        {
            return null;
        }
        if (System.Text.Encoding.UTF8.GetByteCount(term) > MaxTermBytes)
        {
            throw new MaskLimitExceededException("term bytes", MaxTermBytes);
        }
        var key = NormalizeKey(term);
        if (key.Length == 0)
        {
            return null;
        }
        if (key.Count(c => c == ' ') + 1 > MaxWords)
        {
            throw new ArgumentException($"term has more than {MaxWords} words; raise maxWords or split it");
        }
        return (key, new Entry(term, PlaceholderCodec.Slugify(alias)));
    }

    private void EnsureNotFailed()
    {
        if (_failed is not null)
        {
            throw new MaskingException(
                $"detector '{Name}' failed to load terms ({_failed}); construct a new one");
        }
    }

    private static string NormalizeKey(string term) =>
        string.Join(' ', WordPattern().Matches(term).Select(match => match.Value.ToLowerInvariant()));

    private sealed record Entry(string Value, string Label);

    [GeneratedRegex(@"\w+", RegexOptions.CultureInvariant)]
    private static partial Regex WordPattern();
}
