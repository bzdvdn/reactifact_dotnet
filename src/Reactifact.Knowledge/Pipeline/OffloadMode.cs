namespace Reactifact.Knowledge;

/// <summary>How synchronous extractor/IO work is scheduled.</summary>
public enum OffloadMode
{
    /// <summary>Run inline on the calling async context.</summary>
    Inline,
    /// <summary>Run on the thread pool.</summary>
    Thread,
}
