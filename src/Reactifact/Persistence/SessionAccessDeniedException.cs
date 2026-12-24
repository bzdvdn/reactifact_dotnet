namespace Reactifact;

/// <summary>
/// Thrown when an owner-scoped session operation targets a session owned by
/// a different principal (or an unowned/owned mismatch).
/// </summary>
public sealed class SessionAccessDeniedException(string sessionId)
    : UnauthorizedAccessException($"access to session '{sessionId}' is denied")
{
    /// <summary>The session id whose access was denied.</summary>
    public string SessionId { get; } = sessionId;
}
