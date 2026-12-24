namespace Reactifact.Sandbox;

/// <summary>Command normalization helpers for sandbox execution.</summary>
public static class SandboxCommands
{
    /// <summary>Normalizes a shell string to <c>/bin/sh -lc &lt;command&gt;</c>.</summary>
    public static IReadOnlyList<string> Normalize(string command)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (string.IsNullOrWhiteSpace(command))
        {
            throw new ArgumentException("sandbox command must be non-empty", nameof(command));
        }
        if (command.Contains('\0', StringComparison.Ordinal))
        {
            throw new ArgumentException("sandbox command cannot contain NUL", nameof(command));
        }
        return ["/bin/sh", "-lc", command];
    }

    /// <summary>Normalizes an argv sequence for direct execution without a shell.</summary>
    public static IReadOnlyList<string> Normalize(IReadOnlyList<string> command)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (command.Count == 0)
        {
            throw new ArgumentException("sandbox command must contain at least one argument", nameof(command));
        }
        var argv = new string[command.Count];
        for (var index = 0; index < command.Count; index++)
        {
            var part = command[index] ?? throw new ArgumentException("sandbox command arguments cannot be null", nameof(command));
            if (part.Contains('\0', StringComparison.Ordinal))
            {
                throw new ArgumentException("sandbox command cannot contain NUL", nameof(command));
            }
            argv[index] = part;
        }
        if (string.IsNullOrEmpty(argv[0]))
        {
            throw new ArgumentException("sandbox executable must be non-empty", nameof(command));
        }
        return argv;
    }
}
