using System.Text;

namespace Reactifact.AI;

/// <summary>
/// Minimal <c>.env</c> reader (no external dependency). Loads KEY=VALUE pairs
/// into the process environment without overwriting already-set variables,
/// matching the default <c>python-dotenv</c> behaviour.
/// </summary>
public static class DotEnv
{
    /// <summary>Parses <c>.env</c> text into key/value pairs (last assignment wins).</summary>
    public static IReadOnlyDictionary<string, string> Parse(string content)
    {
        ArgumentNullException.ThrowIfNull(content);
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        using var reader = new StringReader(content);
        string? rawLine;
        var first = true;
        while ((rawLine = reader.ReadLine()) is not null)
        {
            if (first && rawLine.Length > 0 && rawLine[0] == '\uFEFF')
            {
                rawLine = rawLine[1..];
            }
            first = false;
            var line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith('#'))
            {
                continue;
            }
            if (line.StartsWith("export ", StringComparison.Ordinal))
            {
                line = line[7..].TrimStart();
            }
            var equals = line.IndexOf('=');
            if (equals <= 0)
            {
                continue;
            }
            var key = line[..equals].Trim();
            if (key.Length == 0 || key.Any(char.IsWhiteSpace))
            {
                continue;
            }
            result[key] = ParseValue(line[(equals + 1)..]);
        }
        return result;
    }

    /// <summary>
    /// Finds and loads the nearest <c>.env</c> file (current directory and its
    /// ancestors, then <see cref="AppContext.BaseDirectory"/> and its ancestors)
    /// and applies its entries to the process environment. Returns the parsed
    /// entries (empty when no file was found).
    /// </summary>
    /// <param name="path">Explicit file path; when null, searches for <c>.env</c>.</param>
    /// <param name="overrideExisting">When true, overwrites existing environment variables.</param>
    public static IReadOnlyDictionary<string, string> Load(string? path = null, bool overrideExisting = false)
    {
        path ??= FindFile();
        if (path is null || !File.Exists(path))
        {
            return new Dictionary<string, string>(StringComparer.Ordinal);
        }
        var entries = Parse(File.ReadAllText(path));
        foreach (var pair in entries)
        {
            if (overrideExisting || Environment.GetEnvironmentVariable(pair.Key) is null)
            {
                Environment.SetEnvironmentVariable(pair.Key, pair.Value);
            }
        }
        return entries;
    }

    /// <summary>Returns the first <c>.env</c> file found near the current/app directory, or null.</summary>
    public static string? FindFile()
    {
        foreach (var start in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
        {
            var directory = new DirectoryInfo(Path.GetFullPath(start));
            while (directory is not null)
            {
                var candidate = Path.Combine(directory.FullName, ".env");
                if (File.Exists(candidate))
                {
                    return candidate;
                }
                directory = directory.Parent;
            }
        }
        return null;
    }

    private static string ParseValue(string raw)
    {
        var value = raw.Trim();
        if (value.Length == 0)
        {
            return "";
        }
        if (value[0] == '\'')
        {
            var end = value.IndexOf('\'', 1);
            return end < 0 ? value[1..] : value[1..end];
        }
        if (value[0] == '"')
        {
            var builder = new StringBuilder();
            for (var i = 1; i < value.Length; i++)
            {
                var ch = value[i];
                if (ch == '"')
                {
                    break;
                }
                if (ch == '\\' && i + 1 < value.Length)
                {
                    i++;
                    builder.Append(value[i] switch
                    {
                        'n' => '\n',
                        'r' => '\r',
                        't' => '\t',
                        '"' => '"',
                        '\\' => '\\',
                        _ => value[i],
                    });
                }
                else
                {
                    builder.Append(ch);
                }
            }
            return builder.ToString();
        }
        var comment = value.IndexOf(" #", StringComparison.Ordinal);
        if (comment >= 0)
        {
            value = value[..comment];
        }
        return value.Trim();
    }
}
