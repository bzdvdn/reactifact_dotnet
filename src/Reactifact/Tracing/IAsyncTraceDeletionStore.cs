namespace Reactifact;

/// <summary>
/// Optional asynchronous single-trace deletion capability used by the
/// dashboard so deleting a trace is durable instead of only hidden in memory.
/// </summary>
public interface IAsyncTraceDeletionStore
{
    /// <summary>Deletes one trace and its review annotations; returns true when it existed.</summary>
    ValueTask<bool> DeleteAsync(string id, CancellationToken cancellationToken = default);
}
