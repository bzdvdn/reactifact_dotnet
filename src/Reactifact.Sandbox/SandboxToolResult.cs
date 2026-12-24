namespace Reactifact.Sandbox;

/// <summary>Result returned by <see cref="SandboxTool"/>: text summary plus structured data.</summary>
/// <param name="Text">Human/model-readable combined output.</param>
/// <param name="Result">Underlying structured sandbox result.</param>
public sealed record SandboxToolResult(string Text, SandboxResult Result)
{
    /// <summary>Whether the command completed successfully.</summary>
    public bool Ok => Result.Ok;
}
