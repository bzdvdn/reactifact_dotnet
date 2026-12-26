using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Reactifact.Cli;

namespace Reactifact.Tests;

public class SkillsTests
{
    private static readonly string[] RequiredSkills =
    [
        "reactifact",
        "reactifact-agents",
        "reactifact-eval",
        "reactifact-knowledge",
        "reactifact-llm",
        "reactifact-migration",
        "reactifact-observability",
        "reactifact-rag",
        "reactifact-testing",
        "reactifact-web",
    ];

    private static string RepoRoot([CallerFilePath] string path = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path)!, "..", ".."));

    private static string SkillsRoot => Path.Combine(RepoRoot(), "skills");

    [Fact]
    public void Bundled_Skills_Have_Frontmatter_Descriptions_And_Valid_Links()
    {
        var directories = Directory.GetDirectories(SkillsRoot)
            .Select(Path.GetFileName)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(RequiredSkills, directories);

        var docLink = new Regex(@"docs/(?:en|ru)/([A-Za-z0-9_./-]+\.md)", RegexOptions.CultureInvariant);
        var problems = new List<string>();
        foreach (var directory in directories)
        {
            var path = Path.Combine(SkillsRoot, directory!, "SKILL.md");
            if (!File.Exists(path))
            {
                problems.Add($"{directory}: missing SKILL.md");
                continue;
            }
            var text = File.ReadAllText(path);
            if (!text.StartsWith("---\n", StringComparison.Ordinal))
            {
                problems.Add($"{directory}: missing frontmatter");
                continue;
            }
            var end = text.IndexOf("\n---", 4, StringComparison.Ordinal);
            if (end < 0)
            {
                problems.Add($"{directory}: unterminated frontmatter");
                continue;
            }
            var frontmatter = text[4..end].Split('\n')
                .Select(line => line.Split(':', 2))
                .Where(parts => parts.Length == 2)
                .ToDictionary(parts => parts[0].Trim(), parts => parts[1].Trim(), StringComparer.Ordinal);
            if (!frontmatter.TryGetValue("name", out var name) || name != directory)
            {
                problems.Add($"{directory}: frontmatter name must match directory");
            }
            if (!frontmatter.TryGetValue("description", out var description) || description.Length < 40)
            {
                problems.Add($"{directory}: description is missing or too short");
            }
            if (text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n')
                    .Count(line => line.StartsWith("```", StringComparison.Ordinal)) % 2 != 0)
            {
                problems.Add($"{directory}: unbalanced code fences");
            }
            foreach (Match match in docLink.Matches(text))
            {
                var docsRoot = Path.Combine(RepoRoot(), "docs");
                var target = Path.Combine(docsRoot, match.Value["docs/".Length..]);
                if (!File.Exists(target))
                {
                    problems.Add($"{directory}: missing docs link {match.Value}");
                }
            }
        }
        Assert.Empty(problems);
    }

    [Fact]
    public void Entry_Skill_Documents_Canonical_Node_Style()
    {
        var text = File.ReadAllText(Path.Combine(SkillsRoot, "reactifact", "SKILL.md"));

        Assert.Contains("[Node]", text);
        Assert.Contains("Reactifact.Generators", text);
        Assert.Contains("NodeContext", text);
        Assert.Contains("dotnet new reactifact-agent", text);
        Assert.Contains("reactifact-agents", text);
    }

    [Fact]
    public async Task Skills_List_Shows_Bundled_Skills_And_Descriptions()
    {
        using var output = new StringWriter();
        using var error = new StringWriter();

        var code = await CliApp.RunAsync(["skills", "list"], output, error);

        Assert.Equal(0, code);
        Assert.Equal("", error.ToString());
        var text = output.ToString();
        foreach (var name in RequiredSkills)
        {
            Assert.Contains(name, text);
        }
        Assert.Contains("install with:", text);
    }

    [Fact]
    public async Task Skills_Show_Prints_Skill_And_Rejects_Unknown()
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var code = await CliApp.RunAsync(["skills", "show", "reactifact"], output, error);

        Assert.Equal(0, code);
        Assert.Equal("", error.ToString());
        var text = output.ToString();
        Assert.StartsWith("---\nname: reactifact\n", text, StringComparison.Ordinal);

        using var missingOutput = new StringWriter();
        using var missingError = new StringWriter();
        var missing = await CliApp.RunAsync(["skills", "show", "does-not-exist"], missingOutput, missingError);
        Assert.Equal(2, missing);
        Assert.Contains("unknown skill", missingError.ToString());
    }

    [Fact]
    public async Task Skills_Install_Writes_Files_And_Respects_Force()
    {
        var directory = Path.Combine(Path.GetTempPath(), "reactifact-skills-tests", Guid.NewGuid().ToString("N"));
        try
        {
            using var output = new StringWriter();
            using var error = new StringWriter();
            var code = await CliApp.RunAsync(
                ["skills", "install", "reactifact-testing", "--to", directory], output, error);

            Assert.Equal(0, code);
            Assert.Equal("", error.ToString());
            var installed = Path.Combine(directory, "reactifact-testing", "SKILL.md");
            Assert.True(File.Exists(installed));
            Assert.StartsWith("---\nname: reactifact-testing\n", await File.ReadAllTextAsync(installed));

            await File.WriteAllTextAsync(installed, "changed");
            using var skipOutput = new StringWriter();
            using var skipError = new StringWriter();
            var skipCode = await CliApp.RunAsync(
                ["skills", "install", "reactifact-testing", "--to", directory], skipOutput, skipError);
            Assert.Equal(0, skipCode);
            Assert.Contains("skip ", skipOutput.ToString());
            Assert.Equal("changed", await File.ReadAllTextAsync(installed));

            using var forceOutput = new StringWriter();
            using var forceError = new StringWriter();
            var forceCode = await CliApp.RunAsync(
                ["skills", "install", "reactifact-testing", "--to", directory, "--force"],
                forceOutput, forceError);
            Assert.Equal(0, forceCode);
            Assert.Contains("install ", forceOutput.ToString());
            Assert.StartsWith("---\nname: reactifact-testing\n", await File.ReadAllTextAsync(installed));
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    public async Task Skills_Command_Rejects_Unknown_Target_And_Skill()
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var badTarget = await CliApp.RunAsync(
            ["skills", "install", "--target", "nope"], output, error);
        Assert.Equal(2, badTarget);
        Assert.Contains("unknown --target", error.ToString());

        using var badOutput = new StringWriter();
        using var badError = new StringWriter();
        var badSkill = await CliApp.RunAsync(
            ["skills", "install", "nope", "--to", Path.GetTempPath()], badOutput, badError);
        Assert.Equal(2, badSkill);
        Assert.Contains("unknown skill", badError.ToString());
    }
}
