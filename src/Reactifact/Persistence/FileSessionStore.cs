using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace Reactifact;

/// <summary>
/// Session store that keeps one JSON snapshot file per session in a directory.
/// Writes are atomic (temp file + move), and session ids are encoded so any
/// string is a safe file name.
/// </summary>
public sealed class FileSessionStore : IConcurrentSessionStore
{
    private readonly object _gate = new();
    private readonly string _directory;

    /// <summary>Creates a store in the given directory, creating it when missing.</summary>
    public FileSessionStore(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        _directory = Path.GetFullPath(directory);
        Directory.CreateDirectory(_directory);
    }

    /// <summary>The directory that holds session files.</summary>
    public string DirectoryPath => _directory;

    /// <inheritdoc />
    public void Save(string sessionId, Context context)
    {
        ValidateSessionId(sessionId);
        ArgumentNullException.ThrowIfNull(context);
        var json = ContextSerializer.ToJson(context);
        lock (_gate)
        {
            using var fileLock = AcquireLockFile(sessionId);
            WriteAtomic(PathFor(sessionId), json);
        }
    }

    /// <inheritdoc />
    public Context? Load(string sessionId) => LoadVersioned(sessionId, out _);

    /// <inheritdoc />
    public Context? LoadVersioned(string sessionId, out long revision)
    {
        ValidateSessionId(sessionId);
        lock (_gate)
        {
            var path = PathFor(sessionId);
            if (!File.Exists(path))
            {
                revision = 0;
                return null;
            }
            var json = File.ReadAllText(path, Encoding.UTF8);
            revision = RevisionOf(json);
            return ContextSerializer.FromJson(json);
        }
    }

    /// <inheritdoc />
    public bool TrySave(string sessionId, Context context, long? expectedRevision, out long revision)
    {
        ValidateSessionId(sessionId);
        ArgumentNullException.ThrowIfNull(context);
        var json = ContextSerializer.ToJson(context);
        lock (_gate)
        {
            using var fileLock = AcquireLockFile(sessionId);
            var path = PathFor(sessionId);
            var exists = File.Exists(path);
            if (expectedRevision is null)
            {
                if (exists)
                {
                    revision = 0;
                    return false;
                }
            }
            else
            {
                if (!exists)
                {
                    revision = 0;
                    return false;
                }
                var existing = File.ReadAllText(path, Encoding.UTF8);
                if (RevisionOf(existing) != expectedRevision.Value)
                {
                    revision = 0;
                    return false;
                }
            }
            WriteAtomic(path, json);
            revision = RevisionOf(json);
            return true;
        }
    }

    /// <inheritdoc />
    public bool Delete(string sessionId)
    {
        ValidateSessionId(sessionId);
        lock (_gate)
        {
            var path = PathFor(sessionId);
            if (!File.Exists(path))
            {
                return false;
            }
            File.Delete(path);
            return true;
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<string> List()
    {
        lock (_gate)
        {
            var result = new List<string>();
            foreach (var path in Directory.EnumerateFiles(_directory, "*.json"))
            {
                var name = Path.GetFileNameWithoutExtension(path);
                if (TryDecode(name, out var sessionId))
                {
                    result.Add(sessionId);
                }
            }
            result.Sort(StringComparer.Ordinal);
            return result;
        }
    }

    private string PathFor(string sessionId) => Path.Combine(_directory, Encode(sessionId) + ".json");

    private FileStream AcquireLockFile(string sessionId)
    {
        var path = Path.Combine(_directory, Encode(sessionId) + ".lock");
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        while (true)
        {
            try
            {
                return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException) when (DateTime.UtcNow < deadline)
            {
                Thread.Sleep(10);
            }
        }
    }

    private static void WriteAtomic(string path, string json)
    {
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, json, new UTF8Encoding(false));
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp))
            {
                File.Delete(temp);
            }
        }
    }

    private static long RevisionOf(string json)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(json));
        var value = BinaryPrimitives.ReadInt64LittleEndian(hash);
        return value == 0 ? 1 : value;
    }

    private static string Encode(string sessionId)
    {
        var bytes = Encoding.UTF8.GetBytes(sessionId);
        return Convert.ToBase64String(bytes).Replace('+', '-').Replace('/', '_').TrimEnd('=');
    }

    private static bool TryDecode(string name, out string sessionId)
    {
        try
        {
            var encoded = name.Replace('-', '+').Replace('_', '/');
            var padding = encoded.Length % 4;
            if (padding > 0)
            {
                encoded += new string('=', 4 - padding);
            }
            sessionId = Encoding.UTF8.GetString(Convert.FromBase64String(encoded));
            return true;
        }
        catch (FormatException)
        {
            sessionId = "";
            return false;
        }
    }

    private static void ValidateSessionId(string sessionId) =>
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
}
