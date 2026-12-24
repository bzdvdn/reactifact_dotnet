namespace Reactifact;

/// <summary>
/// Thrown when a versioned session save detects that another writer changed
/// the same session between load and save.
/// </summary>
public sealed class SessionConcurrencyException(string sessionId)
    : InvalidOperationException($"session '{sessionId}' was modified concurrently; retry the turn")
{
    /// <summary>The conflicting session id.</summary>
    public string SessionId { get; } = sessionId;
}
