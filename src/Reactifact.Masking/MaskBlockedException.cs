namespace Reactifact.Masking;

/// <summary>Thrown when a masking policy blocks a detected span before the request leaves.</summary>
/// <param name="kind">Detected sensitive kind.</param>
/// <param name="detector">Detector name that produced the match.</param>
/// <param name="scopeHash">Short hash of the masking scope.</param>
public sealed class MaskBlockedException(string kind, string detector, string scopeHash = "")
    : MaskingException($"masking policy blocked {kind} (detector {detector})")
{
    /// <summary>Detected sensitive kind.</summary>
    public string Kind { get; } = kind;

    /// <summary>Detector that produced the match.</summary>
    public string Detector { get; } = detector;

    /// <summary>Short hash of the masking scope.</summary>
    public string ScopeHash { get; } = scopeHash;
}
