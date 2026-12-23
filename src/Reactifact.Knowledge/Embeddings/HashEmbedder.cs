using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace Reactifact.Knowledge;

/// <summary>Deterministic placeholder embedder using token hashes.</summary>
public sealed partial class HashEmbedder : IKnowledgeEmbedder
{
    /// <summary>Creates a hash embedder.</summary>
    public HashEmbedder(int dimensions = 768)
    {
        if (dimensions < 1)
        {
            throw new ConfigException("dimensions must be >= 1");
        }
        Dimensions = dimensions;
        Signature = $"default:{dimensions}";
    }

    /// <summary>Vector dimension.</summary>
    public int Dimensions { get; }

    /// <inheritdoc />
    public string Signature { get; }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<float>> EmbedAsync(Chunk chunk, CancellationToken cancellationToken = default)
    {
        var vectors = await EmbedBatchAsync([chunk], cancellationToken).ConfigureAwait(false);
        return vectors[0];
    }

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<IReadOnlyList<float>>> EmbedBatchAsync(
        IReadOnlyList<Chunk> chunks,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(chunks);
        cancellationToken.ThrowIfCancellationRequested();
        var vectors = new List<IReadOnlyList<float>>(chunks.Count);
        foreach (var chunk in chunks)
        {
            var vector = new float[Dimensions];
            foreach (var token in Tokens(chunk.Text))
            {
                var digest = SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(token));
                var index = BitConverter.ToInt32(digest, 0);
                index = (index & 0x7fffffff) % Dimensions;
                var sign = (digest[0] & 1) == 0 ? 1.0 : -1.0;
                vector[index] += (float)sign;
            }
            var norm = Math.Sqrt(vector.Sum(value => (double)value * value));
            if (norm > 0)
            {
                for (var i = 0; i < vector.Length; i++)
                {
                    vector[i] = (float)(vector[i] / norm);
                }
            }
            vectors.Add(vector);
        }
        return ValueTask.FromResult<IReadOnlyList<IReadOnlyList<float>>>(vectors);
    }

    internal static IEnumerable<string> Tokens(string text)
    {
        foreach (Match match in TokenRegex().Matches(text.ToLowerInvariant()))
        {
            yield return match.Value;
        }
    }

    [GeneratedRegex(@"[a-zа-яё0-9]+")]
    private static partial Regex TokenRegex();
}
