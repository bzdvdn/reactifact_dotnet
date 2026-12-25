namespace Reactifact.Cli;

internal sealed class CliUsageException(string message) : Exception(message);

internal sealed class CommandOptions
{
    private readonly Dictionary<string, List<string?>> _values = new(StringComparer.Ordinal);

    public IReadOnlyList<string> Positionals { get; private set; } = [];

    public static CommandOptions Parse(string[] args, IReadOnlySet<string> flags, IReadOnlySet<string> values)
    {
        var result = new CommandOptions();
        var positionals = new List<string>();
        for (var index = 0; index < args.Length; index++)
        {
            var argument = args[index];
            if (argument == "--")
            {
                for (var rest = index + 1; rest < args.Length; rest++)
                {
                    positionals.Add(args[rest]);
                }
                break;
            }
            if (!argument.StartsWith("--", StringComparison.Ordinal))
            {
                positionals.Add(argument);
                continue;
            }
            var name = argument;
            string? inlineValue = null;
            var separator = argument.IndexOf('=');
            if (separator > 0)
            {
                name = argument[..separator];
                inlineValue = argument[(separator + 1)..];
            }
            if (flags.Contains(name))
            {
                if (inlineValue is not null)
                {
                    throw new CliUsageException($"option {name} does not take a value");
                }
                List(result._values, name).Add(null);
            }
            else if (values.Contains(name))
            {
                if (inlineValue is null)
                {
                    if (index + 1 >= args.Length)
                    {
                        throw new CliUsageException($"option {name} requires a value");
                    }
                    inlineValue = args[++index];
                }
                List(result._values, name).Add(inlineValue);
            }
            else
            {
                throw new CliUsageException($"unknown option {name}");
            }
        }
        result.Positionals = positionals;
        return result;
    }

    public bool Flag(string name) => _values.ContainsKey(name);

    public string? Value(string name)
    {
        if (!_values.TryGetValue(name, out var list) || list.Count == 0)
        {
            return null;
        }
        return list[^1];
    }

    public IReadOnlyList<string> Values(string name) =>
        _values.TryGetValue(name, out var list)
            ? list.Where(value => value is not null).Select(value => value!).ToArray()
            : [];

    private static List<string?> List(Dictionary<string, List<string?>> values, string name)
    {
        if (!values.TryGetValue(name, out var list))
        {
            list = [];
            values[name] = list;
        }
        return list;
    }
}
