namespace Reactifact.Masking;

/// <summary>Action applied to a detected sensitive kind.</summary>
public enum MaskAction
{
    /// <summary>Leave the span untouched.</summary>
    Allow,

    /// <summary>Replace the span with a placeholder.</summary>
    Mask,

    /// <summary>Block the request before it leaves the process.</summary>
    Block,
}
