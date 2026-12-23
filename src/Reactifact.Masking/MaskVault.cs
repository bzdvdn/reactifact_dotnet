using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Reactifact.Masking;

/// <summary>Per-request reverse map from placeholders to original values.</summary>
public sealed class MaskVault
{
    private readonly PlaceholderCodec _codec;
    private readonly int _maxEntries;
    private readonly Dictionary<(string Kind, string Label), (string Value, string Restore)> _entries = new();
    private readonly Dictionary<(string Kind, string Label), string> _canonical = new();
    private readonly Dictionary<(string Kind, string Value, string Label), string> _memo = new();

    /// <summary>Creates a vault for one request.</summary>
    /// <param name="codec">Placeholder codec.</param>
    /// <param name="maxEntries">Maximum unique placeholders (default 50 000).</param>
    public MaskVault(PlaceholderCodec codec, int maxEntries = 50_000)
    {
        _codec = codec ?? throw new ArgumentNullException(nameof(codec));
        if (maxEntries < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(maxEntries), "maxEntries must be positive");
        }
        _maxEntries = maxEntries;
    }

    /// <summary>Short hash of the codec scope.</summary>
    public string ScopeHash => _codec.ScopeHash;

    /// <summary>Number of unique placeholders issued for the request.</summary>
    public int Count => _entries.Count;

    /// <summary>Placeholders in replies that were not issued for this request.</summary>
    public int UnknownPlaceholders { get; internal set; }

    /// <summary>Placeholders restored despite non-canonical formatting.</summary>
    public int RepairedPlaceholders { get; internal set; }

    /// <summary>Returns the placeholder token for a detected value.</summary>
    /// <param name="kind">Detected kind.</param>
    /// <param name="value">Canonical value used in the digest.</param>
    /// <param name="label">Optional explicit label (dictionary aliases).</param>
    /// <param name="original">Text to restore (defaults to <paramref name="value"/>).</param>
    public string Token(string kind, string value, string label = "", string? original = null)
    {
        var memoKey = (kind, value, label);
        if (_memo.TryGetValue(memoKey, out var cached))
        {
            return cached;
        }
        var explicitLabel = !string.IsNullOrEmpty(label);
        var sizes = explicitLabel
            ? [_codec.Size]
            : Enumerable.Range(0, 15).Select(index => _codec.Size + index * 2).Where(size => size <= 32).ToArray();
        string token = "";
        (string, string) key = ("", "");
        var found = false;
        foreach (var size in sizes)
        {
            var text = explicitLabel ? label : _codec.Digest(kind, value, size);
            token = _codec.Render(kind, text);
            key = PlaceholderCodec.KeyOf(kind, text);
            if (!_entries.TryGetValue(key, out var owner))
            {
                found = true;
                break;
            }
            if (owner.Value == value)
            {
                token = _canonical[key];
                found = true;
                break;
            }
            if (explicitLabel)
            {
                throw new MaskingException(
                    $"placeholder label '{label}' is already used for another value");
            }
        }
        if (!found)
        {
            throw new MaskingException("could not derive a collision-free placeholder");
        }
        if (!_entries.ContainsKey(key))
        {
            if (_entries.Count >= _maxEntries)
            {
                throw new MaskLimitExceededException("placeholders", _maxEntries);
            }
            _entries[key] = (value, original ?? value);
            _canonical[key] = token;
        }
        _memo[memoKey] = token;
        return token;
    }

    /// <summary>Restores placeholders in text; returns restored text plus unknown/repaired counters.</summary>
    public (string Text, int Unknown, int Repaired) RestoreText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (!text.Contains('['))
        {
            return (text, 0, 0);
        }
        var unknown = 0;
        var repaired = 0;
        var restored = PlaceholderCodec.TokenRegex().Replace(text, match =>
        {
            var key = PlaceholderCodec.KeyOf(match.Groups[1].Value, match.Groups[2].Value);
            if (!_entries.TryGetValue(key, out var entry))
            {
                unknown++;
                return match.Value;
            }
            if (!string.Equals(match.Value, _canonical[key], StringComparison.Ordinal))
            {
                repaired++;
            }
            return entry.Restore;
        });
        return (restored, unknown, repaired);
    }

    /// <summary>Restores placeholders inside JSON string values, or returns null when text is not JSON.</summary>
    public (string Text, int Unknown, int Repaired)? RestoreJson(string text)
    {
        JsonNode? node;
        try
        {
            node = JsonNode.Parse(text);
        }
        catch (JsonException)
        {
            return null;
        }
        if (node is null)
        {
            return null;
        }
        var unknown = 0;
        var repaired = 0;
        node = Walk(node, ref unknown, ref repaired);
        var options = new JsonSerializerOptions
        {
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            WriteIndented = false,
        };
        return (node?.ToJsonString(options) ?? "null", unknown, repaired);
    }

    private JsonNode? Walk(JsonNode? node, ref int unknown, ref int repaired)
    {
        if (node is JsonObject obj)
        {
            var copy = new JsonObject();
            foreach (var pair in obj)
            {
                var key = RestoreString(pair.Key, ref unknown, ref repaired);
                copy[key] = Walk(pair.Value?.DeepClone(), ref unknown, ref repaired);
            }
            return copy;
        }
        if (node is JsonArray array)
        {
            var copy = new JsonArray();
            foreach (var item in array)
            {
                copy.Add(Walk(item?.DeepClone(), ref unknown, ref repaired));
            }
            return copy;
        }
        if (node is JsonValue value && value.TryGetValue<string>(out var text))
        {
            return JsonValue.Create(RestoreString(text, ref unknown, ref repaired));
        }
        return node;
    }

    private string RestoreString(string text, ref int unknown, ref int repaired)
    {
        var restored = RestoreText(text);
        unknown += restored.Unknown;
        repaired += restored.Repaired;
        return restored.Text;
    }
}
