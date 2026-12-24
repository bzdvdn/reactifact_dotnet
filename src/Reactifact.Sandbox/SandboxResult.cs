namespace Reactifact.Sandbox;

/// <summary>Result of executing one command inside a sandbox.</summary>
public sealed record SandboxResult
{
    /// <summary>Normalized argv executed.</summary>
    public IReadOnlyList<string> Command { get; init; } = [];

    /// <summary>Process exit code (124 on timeout, 137 on output overflow).</summary>
    public int ExitCode { get; init; }

    /// <summary>Captured standard output.</summary>
    public string Stdout { get; init; } = "";

    /// <summary>Captured standard error.</summary>
    public string Stderr { get; init; } = "";

    /// <summary>Wall-clock duration in milliseconds.</summary>
    public double DurationMs { get; init; }

    /// <summary>True when the command timed out.</summary>
    public bool TimedOut { get; init; }

    /// <summary>True when output was clipped or exceeded its limit.</summary>
    public bool Truncated { get; init; }

    /// <summary>True when output exceeded the configured byte budget.</summary>
    public bool OutputLimitExceeded { get; init; }

    /// <summary>Backend name.</summary>
    public string Backend { get; init; } = "";

    /// <summary>Sandbox session id.</summary>
    public string SandboxId { get; init; } = "";

    /// <summary>Container image, when applicable.</summary>
    public string Image { get; init; } = "";

    /// <summary>Whether the command completed successfully.</summary>
    public bool Ok => ExitCode == 0 && !TimedOut && !OutputLimitExceeded;
}
