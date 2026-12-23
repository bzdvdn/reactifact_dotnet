using System.Text;

namespace Reactifact;

/// <summary>Loads skill Markdown files and matches them to a situation by keyword overlap.</summary>
public sealed class SkillLibrary
{
    private readonly IReadOnlyList<Skill> _skills;

    /// <summary>Creates a library over parsed skills.</summary>
    public SkillLibrary(IReadOnlyList<Skill> skills)
    {
        ArgumentNullException.ThrowIfNull(skills);
        _skills = skills;
    }

    /// <summary>All loaded skills.</summary>
    public IReadOnlyList<Skill> Skills => _skills;

    /// <summary>Loads every <c>*.md</c> file under a directory (sorted by path).</summary>
    public static SkillLibrary Load(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        if (!Directory.Exists(directory))
        {
            return new SkillLibrary([]);
        }
        var skills = Directory.EnumerateFiles(directory, "*.md", SearchOption.AllDirectories)
            .OrderBy(path => path, StringComparer.Ordinal)
            .Select(path => Parse(File.ReadAllText(path, Encoding.UTF8), Path.GetFileNameWithoutExtension(path)))
            .ToArray();
        return new SkillLibrary(skills);
    }

    /// <summary>Returns skills whose description matches the situation (keyword overlap &gt; 0).</summary>
    public IReadOnlyList<Skill> Match(string situation)
    {
        ArgumentNullException.ThrowIfNull(situation);
        return _skills.Select(skill => (Skill: skill, Score: TokenScorer.Score(skill.Description, situation)))
            .Where(item => item.Score > 0)
            .OrderByDescending(item => item.Score)
            .Select(item => item.Skill)
            .ToArray();
    }

    private static Skill Parse(string text, string fallbackName)
    {
        var normalized = text.Replace("\r\n", "\n", StringComparison.Ordinal);
        var name = fallbackName;
        var description = "";
        var body = normalized.Trim();
        if (normalized.StartsWith("---\n", StringComparison.Ordinal))
        {
            var end = normalized.IndexOf("\n---", 4, StringComparison.Ordinal);
            if (end > 0)
            {
                var frontmatter = normalized[4..end];
                foreach (var line in frontmatter.Split('\n'))
                {
                    var separator = line.IndexOf(':');
                    if (separator <= 0)
                    {
                        continue;
                    }
                    var key = line[..separator].Trim().ToLowerInvariant();
                    var value = line[(separator + 1)..].Trim();
                    if (key == "name" && value.Length > 0)
                    {
                        name = value;
                    }
                    else if (key == "description")
                    {
                        description = value;
                    }
                }
                var rest = normalized[(end + 4)..];
                body = rest.TrimStart('\n').TrimEnd();
            }
        }
        return new Skill(name, description, body);
    }
}
