namespace Reactifact;

/// <summary>Standalone in-process owner registry for custom session stores.</summary>
public sealed class InMemorySessionOwnerStore : ISessionOwnerStore
{
    private readonly object _gate = new();
    private readonly Dictionary<string, string> _owners = new(StringComparer.Ordinal);

    /// <inheritdoc />
    public ValueTask<string?> GetOwnerAsync(string sessionId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        lock (_gate)
        {
            return ValueTask.FromResult(_owners.TryGetValue(sessionId, out var owner) ? owner : null);
        }
    }

    /// <inheritdoc />
    public ValueTask<bool> TryClaimOwnerAsync(string sessionId, string ownerId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerId);
        lock (_gate)
        {
            if (_owners.TryGetValue(sessionId, out var existing))
            {
                return ValueTask.FromResult(string.Equals(existing, ownerId, StringComparison.Ordinal));
            }
            _owners[sessionId] = ownerId;
            return ValueTask.FromResult(true);
        }
    }

    /// <inheritdoc />
    public ValueTask RemoveOwnerAsync(string sessionId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        lock (_gate)
        {
            _owners.Remove(sessionId);
        }
        return ValueTask.CompletedTask;
    }
}
