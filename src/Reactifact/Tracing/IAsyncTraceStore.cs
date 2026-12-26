namespace Reactifact;

/// <summary>
/// Asynchronous trace persistence contract. Built-in stores implement this
/// instead of blocking the caller's async path; the synchronous <see cref="ITraceStore"/>
/// members remain as convenience wrappers for synchronous callers.
/// </summary>
public interface IAsyncTraceStore : ITraceStore
{
    /// <summary>Stores a finished run trace without blocking the calling thread.</summary>
    ValueTask SaveAsync(RunTrace trace, CancellationToken cancellationToken = default);

    /// <summary>Returns the most recently saved trace asynchronously, or null when empty.</summary>
    ValueTask<RunTrace?> LatestAsync(CancellationToken cancellationToken = default);

    /// <summary>Returns a trace by id asynchronously, or null when unknown.</summary>
    ValueTask<RunTrace?> GetAsync(string id, CancellationToken cancellationToken = default);

    /// <summary>Returns all saved traces asynchronously in save order.</summary>
    ValueTask<IReadOnlyList<RunTrace>> ListAsync(CancellationToken cancellationToken = default);

    /// <summary>Removes all saved traces asynchronously.</summary>
    ValueTask ClearAsync(CancellationToken cancellationToken = default);
}
