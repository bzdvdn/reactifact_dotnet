using System.Security.Cryptography;
using System.Text;

namespace Reactifact;

/// <summary>SHA-256 and canonical content addressing helpers.</summary>
public static class Hashing
{
    /// <summary>Returns the lowercase SHA-256 hex digest of UTF-8 text.</summary>
    public static string Sha256Hex(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    }

    /// <summary>Returns the SHA-256 hex digest of a value's canonical JSON.</summary>
    public static string ContentHash(object? value) =>
        Sha256Hex(CanonicalJson.Serialize(value));

    /// <summary>Returns the SHA-256 hex digest using the named canonicalization profile.</summary>
    public static string ContentHash(object? value, string canonicalization) =>
        Sha256Hex(CanonicalJson.Serialize(value, canonicalization));

    /// <summary>Returns the first <paramref name="length"/> characters of the content hash.</summary>
    public static string ShortHash(object? value, int length = 12)
    {
        if (length < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(length), "length must be non-negative");
        }
        var hash = ContentHash(value);
        return hash[..Math.Min(length, hash.Length)];
    }
}
