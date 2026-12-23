using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace Reactifact.Masking;

/// <summary>Exact-term detector over normalized word n-grams, with optional readable aliases.</summary>
public sealed partial class DictionaryDetector : IDetector, IDisposable
{
    private readonly Dictionary<string, Entry> _terms = new(StringComparer.Ordinal);
    private readonly MaskStorage _storage;
    private SqliteConnection? _connection;
    private int _sqliteCount;
    private string? _failed;
    private bool _built;

    /// <summary>Creates a dictionary detector over terms or term-to-alias mappings.</summary>
    /// <param name="terms">Terms to detect.</param>
    /// <param name="kind">Detected kind (default <c>term</c>).</param>
    /// <param name="maxWords">Maximum words in one term (default 4).</param>
    /// <param name="maxTerms">Maximum number of terms (default 250 000).</param>
    /// <param name="maxTermBytes">Maximum UTF-8 byte length of a term (default 256).</param>
    /// <param name="name">Detector name (default <c>dictionary</c>).</param>
    /// <param name="storage">Memory or SQLite term storage (default memory).</param>
    /// <param name="path">SQLite database path when <paramref name="storage"/> is SQLite (default <c>:memory:</c>).</param>
    public DictionaryDetector(
        IEnumerable<KeyValuePair<string, string>>? terms = null,
        string kind = "term",
        int maxWords = 4,
        int maxTerms = 250_000,
        int maxTermBytes = 256,
        string name = "dictionary",
        MaskStorage storage = MaskStorage.Memory,
        string path = ":memory:")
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
        _storage = storage;
        if (storage == MaskStorage.Sqlite)
        {
            if (!string.Equals(path, ":memory:", StringComparison.Ordinal))
            {
                var fullPath = Path.GetFullPath(path);
                var directory = Path.GetDirectoryName(fullPath);
                if (!string.IsNullOrEmpty(directory))
                {
                    Directory.CreateDirectory(directory);
                }
                path = fullPath;
            }
            _connection = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = path,
                Pooling = false,
            }.ToString());
            _connection.Open();
            using var create = _connection.CreateCommand();
            create.CommandText = """
                CREATE TABLE IF NOT EXISTS terms (
                    key TEXT PRIMARY KEY NOT NULL,
                    value TEXT NOT NULL,
                    label TEXT NOT NULL
                );
                """;
            create.ExecuteNonQuery();
            using var count = _connection.CreateCommand();
            count.CommandText = "SELECT COUNT(*) FROM terms;";
            _sqliteCount = Convert.ToInt32(count.ExecuteScalar());
        }
        if (terms is not null)
        {
            Extend(terms);
        }
        _built = terms is not null;
    }

    /// <summary>Creates a dictionary detector over plain terms.</summary>
    public DictionaryDetector(
        IEnumerable<string> terms,
        string kind = "term",
        int maxWords = 4,
        MaskStorage storage = MaskStorage.Memory,
        string path = ":memory:")
        : this(terms.Select(term => new KeyValuePair<string, string>(term, "")), kind, maxWords,
            storage: storage, path: path)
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
    public int Count => _storage == MaskStorage.Sqlite ? _sqliteCount : _terms.Count;

    /// <summary>Storage backend used for terms.</summary>
    public MaskStorage Storage => _storage;

    /// <summary>Adds terms; existing normalized keys win. A failure poisons the detector.</summary>
    public void Extend(IEnumerable<KeyValuePair<string, string>> terms)
    {
        ArgumentNullException.ThrowIfNull(terms);
        EnsureNotFailed();
        if (_storage == MaskStorage.Sqlite)
        {
            ExtendSqlite(terms);
            return;
        }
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

    private void ExtendSqlite(IEnumerable<KeyValuePair<string, string>> terms)
    {
        var connection = _connection ?? throw new MaskingException("dictionary SQLite connection is closed");
        var startCount = _sqliteCount;
        try
        {
            using var transaction = connection.BeginTransaction();
            foreach (var pair in terms)
            {
                var entry = PrepareEntry(pair.Key, pair.Value);
                if (entry is null)
                {
                    continue;
                }
                using (var exists = connection.CreateCommand())
                {
                    exists.Transaction = transaction;
                    exists.CommandText = "SELECT 1 FROM terms WHERE key = @key LIMIT 1;";
                    exists.Parameters.AddWithValue("key", entry.Value.Key);
                    if (exists.ExecuteScalar() is not null)
                    {
                        continue;
                    }
                }
                if (_sqliteCount >= MaxTerms)
                {
                    throw new MaskLimitExceededException("terms", MaxTerms);
                }
                using var insert = connection.CreateCommand();
                insert.Transaction = transaction;
                insert.CommandText = "INSERT INTO terms (key, value, label) VALUES (@key, @value, @label);";
                insert.Parameters.AddWithValue("key", entry.Value.Key);
                insert.Parameters.AddWithValue("value", entry.Value.Term.Value);
                insert.Parameters.AddWithValue("label", entry.Value.Term.Label);
                insert.ExecuteNonQuery();
                _sqliteCount++;
            }
            transaction.Commit();
        }
        catch (Exception ex)
        {
            _sqliteCount = startCount;
            _failed = $"{ex.GetType().Name}: {ex.Message}";
            throw;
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

    /// <summary>Adds plain terms; existing normalized keys win.</summary>
    public void Extend(IEnumerable<string> terms) =>
        Extend(terms.Select(term => new KeyValuePair<string, string>(term, "")));

    /// <inheritdoc />
    public IEnumerable<MaskSpan> Find(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        EnsureNotFailed();
        if (!_built)
        {
            _built = true;
        }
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
                var term = Lookup(key);
                if (term is not null)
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

    private Entry? Lookup(string key)
    {
        if (_storage == MaskStorage.Memory)
        {
            return _terms.TryGetValue(key, out var term) ? term : null;
        }
        var connection = _connection ?? throw new MaskingException("dictionary SQLite connection is closed");
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT value, label FROM terms WHERE key = @key LIMIT 1;";
        command.Parameters.AddWithValue("key", key);
        using var reader = command.ExecuteReader();
        return reader.Read() ? new Entry(reader.GetString(0), reader.GetString(1)) : null;
    }

    /// <summary>Closes the underlying SQLite connection (no-op for memory storage).</summary>
    public void Close()
    {
        _connection?.Dispose();
        _connection = null;
    }

    /// <inheritdoc />
    public void Dispose() => Close();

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
