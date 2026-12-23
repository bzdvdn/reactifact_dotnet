using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Reactifact.Knowledge;

/// <summary>Deterministic document hashing including content type and metadata.</summary>
public static class ContentHash
{
    /// <summary>Returns the SHA-256 hex digest of bytes, content type and sorted metadata.</summary>
    public static string Of(RawDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var metadata = JsonSerializer.Serialize(document.Metadata, JsonDefaults.Options);
        var bytes = Encoding.UTF8.GetBytes(document.ContentType + "\n" + metadata);
        var combined = new byte[document.Data.Length + bytes.Length];
        Buffer.BlockCopy(document.Data, 0, combined, 0, document.Data.Length);
        Buffer.BlockCopy(bytes, 0, combined, document.Data.Length, bytes.Length);
        return Convert.ToHexStringLower(SHA256.HashData(combined));
    }

    /// <summary>Returns the SHA-256 hex digest of UTF-8 text or bytes.</summary>
    public static string Sha256(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data));

    /// <summary>Returns the SHA-256 hex digest of UTF-8 text.</summary>
    public static string Sha256(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
}
