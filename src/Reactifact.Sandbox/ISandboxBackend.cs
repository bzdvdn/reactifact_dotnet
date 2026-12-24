namespace Reactifact.Sandbox;

/// <summary>Factory of isolated sandbox sessions.</summary>
public interface ISandboxBackend
{
    /// <summary>Backend name.</summary>
    string Name { get; }

    /// <summary>Policy type accepted by this backend.</summary>
    Type PolicyType { get; }

    /// <summary>Opens a new sandbox session; pass null to use the backend default policy.</summary>
    ValueTask<ISandbox> OpenAsync(SandboxPolicy? policy = null, CancellationToken cancellationToken = default);
}
