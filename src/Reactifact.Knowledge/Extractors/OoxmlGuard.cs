using System.IO.Compression;

namespace Reactifact.Knowledge;

internal static class OoxmlGuard
{
    public const int DefaultMaxUncompressed = 64 * 1024 * 1024;
    public const int DefaultMaxRatio = 200;

    public static void Check(byte[] data, int maxUncompressed = DefaultMaxUncompressed, int maxRatio = DefaultMaxRatio)
    {
        ArgumentNullException.ThrowIfNull(data);
        ZipArchive archive;
        try
        {
            archive = new ZipArchive(new MemoryStream(data, writable: false), ZipArchiveMode.Read, leaveOpen: false);
        }
        catch (InvalidDataException ex)
        {
            throw new KnowledgeException("not a valid OOXML document (zip container)", ex);
        }
        using (archive)
        {
            long total = 0;
            long compressed = 0;
            foreach (var entry in archive.Entries)
            {
                total += entry.Length;
                compressed += Math.Max(1, entry.CompressedLength);
            }
            if (total > maxUncompressed)
            {
                throw new KnowledgeException(
                    $"OOXML document declares {total} uncompressed bytes (limit {maxUncompressed})");
            }
            if (total / (double)compressed > maxRatio)
            {
                throw new KnowledgeException(
                    $"OOXML expansion ratio {total / (double)compressed:F0}x exceeds {maxRatio}x");
            }
        }
    }

    public static string? ReadEntry(byte[] data, string name)
    {
        using var archive = new ZipArchive(new MemoryStream(data, writable: false), ZipArchiveMode.Read);
        var entry = archive.GetEntry(name);
        if (entry is null)
        {
            return null;
        }
        using var stream = entry.Open();
        using var reader = new StreamReader(stream, System.Text.Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }
}
