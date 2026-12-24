namespace Reactifact.Sandbox;

/// <summary>Base error raised by sandbox backends or command helpers.</summary>
public class SandboxError : Exception
{
    /// <summary>Creates a sandbox error.</summary>
    public SandboxError(string message) : base(message)
    {
    }

    /// <summary>Creates a sandbox error with an inner exception.</summary>
    public SandboxError(string message, Exception innerException) : base(message, innerException)
    {
    }
}
