using System.Text;

namespace Reactifact.Cli;

internal sealed record SkillDocument(
    string Name,
    string Description,
    string Content,
    IReadOnlyDictionary<string, string> Files);

internal static class SkillCatalog
{
    private const string ResourcePrefix = "Reactifact.Cli.skills.";
    private static readonly Lazy<IReadOnlyList<SkillDocument>> Documents = new(LoadAll);

    public static IReadOnlyList<SkillDocument> List() => Documents.Value;

    public static SkillDocument? Find(string name) =>
        Documents.Value.FirstOrDefault(skill => string.Equals(skill.Name, name, StringComparison.Ordinal));

    private static IReadOnlyList<SkillDocument> LoadAll()
    {
        var assembly = typeof(SkillCatalog).Assembly;
        var bySkill = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        foreach (var resource in assembly.GetManifestResourceNames()
                     .Where(name => name.StartsWith(ResourcePrefix, StringComparison.Ordinal)))
        {
            var relative = resource[ResourcePrefix.Length..]
                .Replace('\\', '/')
                .TrimStart('/');
            var separator = relative.IndexOf('/');
            if (separator <= 0)
            {
                continue;
            }
            var skillName = relative[..separator];
            var filePath = relative[(separator + 1)..];
            if (filePath.Length == 0)
            {
                continue;
            }
            using var stream = assembly.GetManifestResourceStream(resource);
            if (stream is null)
            {
                continue;
            }
            using var reader = new StreamReader(stream, Encoding.UTF8);
            if (!bySkill.TryGetValue(skillName, out var files))
            {
                files = new Dictionary<string, string>(StringComparer.Ordinal);
                bySkill[skillName] = files;
            }
            files[filePath] = reader.ReadToEnd();
        }
        var documents = new List<SkillDocument>(bySkill.Count);
        foreach (var (folder, files) in bySkill)
        {
            if (!files.TryGetValue("SKILL.md", out var content))
            {
                continue;
            }
            ParseFrontmatter(content, out var name, out var description);
            documents.Add(new SkillDocument(
                string.IsNullOrWhiteSpace(name) ? folder : name,
                description,
                content,
                files));
        }
        return documents.OrderBy(document => document.Name, StringComparer.Ordinal).ToArray();
    }

    private static void ParseFrontmatter(string content, out string? name, out string description)
    {
        name = null;
        description = "";
        var normalized = content.Replace("\r\n", "\n", StringComparison.Ordinal);
        if (!normalized.StartsWith("---\n", StringComparison.Ordinal))
        {
            return;
        }
        var end = normalized.IndexOf("\n---", 4, StringComparison.Ordinal);
        if (end < 0)
        {
            return;
        }
        foreach (var line in normalized[4..end].Split('\n'))
        {
            var separator = line.IndexOf(':');
            if (separator <= 0)
            {
                continue;
            }
            var key = line[..separator].Trim();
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
    }
}
