namespace Reactifact.Sandbox;

/// <summary>One live isolated execution environment (an external resource, not a Context artifact).</summary>
public interface ISandbox : IAsyncDisposable
{
    /// <summary>Unique session id.</summary>
    string Id { get; }

    /// <summary>Backend name.</summary>
    string Backend { get; }

    /// <summary>Effective policy.</summary>
    SandboxPolicy Policy { get; }

    /// <summary>Image the sandbox runs, when applicable.</summary>
    string Image { get; }

    /// <summary>Executes one command inside the sandbox.</summary>
    ValueTask<SandboxResult> RunAsync(
        object command,
        string? cwd = null,
        double? timeout = null,
        IReadOnlyDictionary<string, string>? env = null,
        object? stdin = null,
        CancellationToken cancellationToken = default);

    /// <summary>Reads a file from the sandbox.</summary>
    ValueTask<byte[]> ReadFileAsync(string path, CancellationToken cancellationToken = default);

    /// <summary>Writes a string or byte array to a file in the sandbox.</summary>
    ValueTask WriteFileAsync(string path, object data, CancellationToken cancellationToken = default);

    /// <summary>Closes the sandbox; idempotent.</summary>
    ValueTask CloseAsync();
}
