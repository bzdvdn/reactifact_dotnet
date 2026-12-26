using System.Text;

namespace Reactifact.Cli;

internal static class SkillsCommand
{
    private const string Usage = """
        reactifact skills — list, show or install bundled coding-agent skills

        Usage:
          reactifact skills list
          reactifact skills show <name>
          reactifact skills install [names...] [--target agents|claude|opencode|both|all|auto]
                                    [--to <dir>] [--force]

        Targets (relative to the current directory):
          agents    .agents/skills      (Codex, Cursor, Gemini CLI, Copilot, OpenCode)
          claude    .claude/skills      (Claude Code)
          opencode  .opencode/skills    (OpenCode)
          both      agents + claude
          all       agents + claude + opencode
          auto      existing skills directories, else agents
        """;

    private static readonly HashSet<string> InstallFlags = new(StringComparer.Ordinal) { "--force", "--help" };

    private static readonly HashSet<string> InstallValues = new(StringComparer.Ordinal) { "--target", "--to" };

    public static async Task<int> RunAsync(string[] args, TextWriter output, TextWriter error)
    {
        if (args.Length == 0 || args[0] is "help" or "--help" or "-h")
        {
            await output.WriteLineAsync(Usage).ConfigureAwait(false);
            return 0;
        }
        return args[0] switch
        {
            "list" => await ListAsync(args[1..], output, error).ConfigureAwait(false),
            "show" => await ShowAsync(args[1..], output, error).ConfigureAwait(false),
            "install" => await InstallAsync(args[1..], output, error).ConfigureAwait(false),
            _ => await UnknownAsync(args[0], error).ConfigureAwait(false),
        };
    }

    private static async Task<int> ListAsync(string[] args, TextWriter output, TextWriter error)
    {
        if (args.Length > 0)
        {
            if (args[0] is "--help" or "-h")
            {
                await output.WriteLineAsync(Usage).ConfigureAwait(false);
                return 0;
            }
            await error.WriteLineAsync($"unexpected argument '{args[0]}'").ConfigureAwait(false);
            return 2;
        }
        var skills = SkillCatalog.List();
        if (skills.Count == 0)
        {
            await error.WriteLineAsync("no bundled skills found").ConfigureAwait(false);
            return 1;
        }
        var width = skills.Max(skill => skill.Name.Length);
        foreach (var skill in skills)
        {
            await output.WriteLineAsync($"{skill.Name.PadRight(width)}  {skill.Description}").ConfigureAwait(false);
        }
        await output.WriteLineAsync().ConfigureAwait(false);
        await output.WriteLineAsync("install with: reactifact skills install [name ...]").ConfigureAwait(false);
        return 0;
    }

    private static async Task<int> ShowAsync(string[] args, TextWriter output, TextWriter error)
    {
        if (args.Length == 1 && args[0] is "--help" or "-h")
        {
            await output.WriteLineAsync(Usage).ConfigureAwait(false);
            return 0;
        }
        if (args.Length != 1)
        {
            await error.WriteLineAsync("usage: reactifact skills show <name>").ConfigureAwait(false);
            return 2;
        }
        var skill = SkillCatalog.Find(args[0]);
        if (skill is null)
        {
            await WriteUnknownAsync(args[0], error).ConfigureAwait(false);
            return 2;
        }
        await output.WriteAsync(skill.Content).ConfigureAwait(false);
        return 0;
    }

    private static async Task<int> InstallAsync(string[] args, TextWriter output, TextWriter error)
    {
        CommandOptions options;
        try
        {
            options = CommandOptions.Parse(args, InstallFlags, InstallValues);
        }
        catch (CliUsageException ex)
        {
            await error.WriteLineAsync(ex.Message).ConfigureAwait(false);
            return 2;
        }
        if (options.Flag("--help"))
        {
            await output.WriteLineAsync(Usage).ConfigureAwait(false);
            return 0;
        }
        var target = options.Value("--target") ?? "agents";
        if (target is not ("agents" or "claude" or "opencode" or "both" or "all" or "auto"))
        {
            await error.WriteLineAsync($"unknown --target '{target}' (use agents, claude, opencode, both, all or auto)")
                .ConfigureAwait(false);
            return 2;
        }
        var skills = SkillCatalog.List();
        var names = options.Positionals.Count == 0 ? skills.Select(skill => skill.Name).ToArray() : options.Positionals;
        var selected = new List<SkillDocument>(names.Count);
        foreach (var name in names)
        {
            var skill = SkillCatalog.Find(name);
            if (skill is null)
            {
                await WriteUnknownAsync(name, error).ConfigureAwait(false);
                return 2;
            }
            selected.Add(skill);
        }
        var currentDirectory = Directory.GetCurrentDirectory();
        IReadOnlyList<string> directories;
        try
        {
            directories = ResolveTargets(currentDirectory, target, options.Value("--to"));
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or NotSupportedException)
        {
            await error.WriteLineAsync(ex.Message).ConfigureAwait(false);
            return 2;
        }
        var force = options.Flag("--force");
        var installed = 0;
        try
        {
            foreach (var directory in directories)
            {
                foreach (var skill in selected)
                {
                    var destinationRoot = Path.Combine(directory, skill.Name);
                    if (Directory.Exists(destinationRoot) && !force)
                    {
                        await output.WriteLineAsync($"skip  {DisplayPath(currentDirectory, destinationRoot)} (exists; use --force to overwrite)")
                            .ConfigureAwait(false);
                        continue;
                    }
                    if (Directory.Exists(destinationRoot))
                    {
                        Directory.Delete(destinationRoot, recursive: true);
                    }
                    foreach (var (relativePath, content) in skill.Files)
                    {
                        var destination = Path.Combine(
                            destinationRoot,
                            relativePath.Replace('/', Path.DirectorySeparatorChar));
                        var parent = Path.GetDirectoryName(destination);
                        if (!string.IsNullOrEmpty(parent))
                        {
                            Directory.CreateDirectory(parent);
                        }
                        await File.WriteAllTextAsync(destination, content, new UTF8Encoding(false)).ConfigureAwait(false);
                    }
                    await output.WriteLineAsync($"install {DisplayPath(currentDirectory, destinationRoot)}").ConfigureAwait(false);
                    installed++;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await error.WriteLineAsync(ex.Message).ConfigureAwait(false);
            return 1;
        }
        if (installed == 0)
        {
            await output.WriteLineAsync("nothing to install (already present; use --force to overwrite)").ConfigureAwait(false);
        }
        return 0;
    }

    private static IReadOnlyList<string> ResolveTargets(string currentDirectory, string target, string? explicitTo)
    {
        if (!string.IsNullOrWhiteSpace(explicitTo))
        {
            return [Path.GetFullPath(explicitTo, currentDirectory)];
        }
        var relativeTargets = target switch
        {
            "agents" => [".agents/skills"],
            "claude" => [".claude/skills"],
            "opencode" => [".opencode/skills"],
            "both" => [".agents/skills", ".claude/skills"],
            "all" => [".agents/skills", ".claude/skills", ".opencode/skills"],
            "auto" => new[] { ".agents", ".claude", ".opencode" }
                .Where(directory => Directory.Exists(Path.Combine(currentDirectory, directory)))
                .Select(directory => $"{directory}/skills")
                .DefaultIfEmpty(".agents/skills")
                .ToArray(),
            _ => throw new ArgumentException($"unknown target '{target}'"),
        };
        return relativeTargets.Select(relative => Path.GetFullPath(relative, currentDirectory)).ToArray();
    }

    private static string DisplayPath(string currentDirectory, string path)
    {
        var relative = Path.GetRelativePath(currentDirectory, path);
        return relative.StartsWith("..", StringComparison.Ordinal) ? path : relative;
    }

    private static async Task<int> UnknownAsync(string command, TextWriter error)
    {
        await error.WriteLineAsync($"unknown skills command '{command}'").ConfigureAwait(false);
        await error.WriteLineAsync(Usage).ConfigureAwait(false);
        return 2;
    }

    private static async Task WriteUnknownAsync(string name, TextWriter error)
    {
        var available = string.Join(", ", SkillCatalog.List().Select(skill => skill.Name));
        await error.WriteLineAsync($"unknown skill '{name}' (available: {available})").ConfigureAwait(false);
    }
}
