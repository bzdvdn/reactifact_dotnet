namespace Reactifact.Sandbox;

/// <summary>The configured sandbox backend or CLI cannot be reached or started.</summary>
public sealed class SandboxUnavailable : SandboxError
{
    /// <summary>Creates an unavailable error.</summary>
    public SandboxUnavailable(string message) : base(message)
    {
    }

    /// <summary>Creates an unavailable error with an inner exception.</summary>
    public SandboxUnavailable(string message, Exception innerException) : base(message, innerException)
    {
    }
}
