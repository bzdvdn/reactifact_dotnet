namespace Reactifact;

/// <summary>
/// Asynchronous single-blob checkpoint contract. Built-in stores implement this
/// in addition to <see cref="ICheckpointStore"/> so async hosts never block on
/// database I/O; synchronous members remain convenience wrappers.
/// </summary>
public interface IAsyncCheckpointStore : ICheckpointStore
{
    /// <summary>Saves a context snapshot asynchronously, replacing the previous checkpoint.</summary>
    ValueTask SaveAsync(Context context, CancellationToken cancellationToken = default);

    /// <summary>Loads the saved context snapshot asynchronously, or null when absent.</summary>
    ValueTask<Context?> LoadAsync(CancellationToken cancellationToken = default);

    /// <summary>Deletes the saved checkpoint asynchronously; returns true when it existed.</summary>
    ValueTask<bool> DeleteAsync(CancellationToken cancellationToken = default);
}
