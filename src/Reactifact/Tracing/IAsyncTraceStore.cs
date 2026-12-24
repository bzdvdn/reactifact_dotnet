namespace Reactifact;

/// <summary>
/// Optional asynchronous trace persistence contract. Stores that persist
/// traces out of process should implement this in addition to
/// <see cref="ITraceStore"/> so the runtime never blocks the caller's async
/// path while saving a trace.
/// </summary>
public interface IAsyncTraceStore : ITraceStore
{
    /// <summary>Stores a finished run trace without blocking the calling thread.</summary>
    ValueTask SaveAsync(RunTrace trace, CancellationToken cancellationToken = default);
}
