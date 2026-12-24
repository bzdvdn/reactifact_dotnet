namespace Reactifact;

/// <summary>Content-addressed archive for raw source bytes.</summary>
public interface ICaptureStore
{
    /// <summary>Stores raw bytes and returns their lowercase SHA-256 digest.</summary>
    ValueTask<string> PutAsync(byte[] raw, CancellationToken cancellationToken = default);

    /// <summary>Fetches bytes by SHA-256 digest, or null when absent.</summary>
    ValueTask<byte[]?> GetAsync(string digest, CancellationToken cancellationToken = default);
}
