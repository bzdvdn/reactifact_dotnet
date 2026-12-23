using System.Security.Cryptography;
using System.Text;

namespace Reactifact.Knowledge;

/// <summary>Stable embedding cache key helpers.</summary>
public static class EmbeddingCacheKey
{
    /// <summary>Builds a cache key from the embedder signature and chunk text hash.</summary>
    public static string Create(string signature, string text)
    {
        ArgumentNullException.ThrowIfNull(signature);
        ArgumentNullException.ThrowIfNull(text);
        var digest = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
        return $"{signature}:{digest}";
    }
}
