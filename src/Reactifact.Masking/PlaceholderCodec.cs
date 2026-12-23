using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Reactifact.Masking;

/// <summary>
/// Renders deterministic placeholders from an HMAC digest of scope, kind and
/// value, and parses tolerant variants on restore.
/// </summary>
public sealed partial class PlaceholderCodec
{
    private readonly byte[] _key;

    /// <summary>Creates a codec.</summary>
    /// <param name="key">Optional UTF-8 key; when null a random 32-byte key is generated.</param>
    /// <param name="scope">Masking scope included in token digests and the scope hash.</param>
    /// <param name="size">Digest prefix length in characters (clamped to 4..40, default 8).</param>
    public PlaceholderCodec(string? key = null, string scope = "default", int size = 8)
    {
        _key = key is null ? RandomNumberGenerator.GetBytes(32) : Encoding.UTF8.GetBytes(key);
        Scope = scope ?? "";
        Size = Math.Clamp(size, 4, 40);
        ScopeHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Scope))).ToLowerInvariant()[..12];
    }

    /// <summary>Masking scope.</summary>
    public string Scope { get; }

    /// <summary>Short SHA-256 prefix of <see cref="Scope"/>.</summary>
    public string ScopeHash { get; }

    /// <summary>Default digest prefix length.</summary>
    public int Size { get; }

    /// <summary>Computes the deterministic digest for a kind/value pair.</summary>
    public string Digest(string kind, string value, int? size = null)
    {
        var payload = Encoding.UTF8.GetBytes($"{Scope}\0{KindTag(kind)}\0{value}");
        var hash = HMACSHA256.HashData(_key, payload);
        var text = Base32(hash).ToLowerInvariant().TrimEnd('=');
        return text[..Math.Min(text.Length, size ?? Size)];
    }

    /// <summary>Renders a placeholder token.</summary>
    public string Render(string kind, string label) => $"[[{KindTag(kind)}:{label}]]";

    /// <summary>Normalized lookup key for a kind and label.</summary>
    public static (string Kind, string Label) KeyOf(string kind, string label) =>
        (KindTag(kind), label.ToLowerInvariant());

    /// <summary>Normalizes a kind to a token-safe uppercase tag.</summary>
    public static string KindTag(string kind)
    {
        var tag = NonKindCharacters().Replace(kind ?? "", "_").Trim('_').ToUpperInvariant();
        if (tag.Length == 0)
        {
            tag = "MASK";
        }
        if (!char.IsLetter(tag[0]))
        {
            tag = "MASK_" + tag;
        }
        return tag.Length > 24 ? tag[..24] : tag;
    }

    /// <summary>Creates a readable, token-safe label from a dictionary alias.</summary>
    public static string Slugify(string? label)
    {
        if (string.IsNullOrWhiteSpace(label))
        {
            return "";
        }
        var slug = NonSlugCharacters().Replace(label.Trim(), "-").Trim('-');
        if (slug.Length == 0)
        {
            return "";
        }
        if (slug.Length > 40)
        {
            var digest = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(label))).ToLowerInvariant()[..6];
            slug = $"{slug[..32].TrimEnd('-')}-{digest}";
        }
        return slug;
    }

    /// <summary>Replaces placeholder tokens with spaces while preserving offsets.</summary>
    public static string StripPlaceholders(string text) =>
        TokenPattern().Replace(text, match => new string(' ', match.Length));

    internal static Regex TokenRegex() => TokenPattern();

    private static string Base32(byte[] data)
    {
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        var builder = new StringBuilder((data.Length * 8 + 4) / 5);
        var buffer = 0;
        var bits = 0;
        foreach (var value in data)
        {
            buffer = (buffer << 8) | value;
            bits += 8;
            while (bits >= 5)
            {
                builder.Append(alphabet[(buffer >> (bits - 5)) & 31]);
                bits -= 5;
            }
        }
        if (bits > 0)
        {
            builder.Append(alphabet[(buffer << (5 - bits)) & 31]);
        }
        while (builder.Length % 8 != 0)
        {
            builder.Append('=');
        }
        return builder.ToString();
    }

    [GeneratedRegex(@"[^A-Za-z0-9_]+", RegexOptions.CultureInvariant)]
    private static partial Regex NonKindCharacters();

    [GeneratedRegex(@"[^\w.-]+", RegexOptions.CultureInvariant)]
    private static partial Regex NonSlugCharacters();

    [GeneratedRegex(@"\[{1,2}\s*([A-Za-z][A-Za-z0-9_]*)\s*[:：]\s*([^\s\[\]:：]{1,64})\s*\]{1,2}", RegexOptions.CultureInvariant)]
    private static partial Regex TokenPattern();
}
