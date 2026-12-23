using System.Text;

namespace Reactifact;

/// <summary>
/// Session store that keeps one JSON snapshot file per session in a directory.
/// Writes are atomic (temp file + move), and session ids are encoded so any
/// string is a safe file name.
/// </summary>
public sealed class FileSessionStore : ISessionStore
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
            var path = PathFor(sessionId);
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
    }

    /// <inheritdoc />
    public Context? Load(string sessionId)
    {
        ValidateSessionId(sessionId);
        lock (_gate)
        {
            var path = PathFor(sessionId);
            return File.Exists(path) ? ContextSerializer.FromJson(File.ReadAllText(path, Encoding.UTF8)) : null;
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
