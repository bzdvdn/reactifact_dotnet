using System.Security.Cryptography;
using System.Text;

namespace Reactifact.Knowledge;

/// <summary>Deterministic UUIDv5 point ids (URL namespace) for chunks.</summary>
public static class PointIds
{
    private static readonly byte[] UrlNamespace =
    [
        0x6b, 0xa7, 0xb8, 0x10, 0x9d, 0xad, 0x11, 0xd1,
        0x80, 0xb4, 0x00, 0xc0, 0x4f, 0xd4, 0x30, 0xc8,
    ];

    /// <summary>Deterministic point id for one chunk body.</summary>
    public static Guid PointId(string sourceUri, string chunkText, object? chunkIndex = null)
    {
        ArgumentNullException.ThrowIfNull(sourceUri);
        ArgumentNullException.ThrowIfNull(chunkText);
        var identity = chunkIndex is null ? sourceUri : $"{sourceUri}#{chunkIndex}";
        var name = Encoding.UTF8.GetBytes($"{identity}\n{chunkText}");
        var source = new byte[UrlNamespace.Length + name.Length];
        Buffer.BlockCopy(UrlNamespace, 0, source, 0, UrlNamespace.Length);
        Buffer.BlockCopy(name, 0, source, UrlNamespace.Length, name.Length);
        var hash = SHA1.HashData(source);
        var bytes = hash[..16];
        bytes[6] = (byte)((bytes[6] & 0x0f) | 0x50);
        bytes[8] = (byte)((bytes[8] & 0x3f) | 0x80);
        return new Guid(bytes, bigEndian: true);
    }

    /// <summary>Point id of a chunk using its <c>chunk_index</c> metadata when present.</summary>
    public static Guid ChunkPointId(Chunk chunk)
    {
        ArgumentNullException.ThrowIfNull(chunk);
        object? index = null;
        if (chunk.Metadata.TryGetValue("chunk_index", out var value) && value is not null)
        {
            index = value;
        }
        return PointId(chunk.SourceUri, chunk.Text, index);
    }
}
