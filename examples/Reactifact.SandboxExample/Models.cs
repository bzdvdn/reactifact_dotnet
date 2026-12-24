namespace Reactifact.SandboxExample;

/// <summary>A Python snippet to execute inside a sandbox.</summary>
public sealed record CodeTask(string Title = "compound growth", string Code = SandboxExample.DefaultCode);

/// <summary>Typed result of running a code task in a sandbox.</summary>
public sealed record CodeResult(string Title, int ExitCode, string Stdout = "", string Stderr = "", IReadOnlyDictionary<string, object?>? Output = null);
