namespace Reactifact.Sandbox;

/// <summary>The sandbox session was already closed.</summary>
public sealed class SandboxClosed : SandboxError
{
    /// <summary>Creates a closed-session error.</summary>
    public SandboxClosed(string message) : base(message)
    {
    }
}
