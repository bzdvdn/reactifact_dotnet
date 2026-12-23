namespace Reactifact;

/// <summary>Which artifact side a trace column inspects.</summary>
public enum TraceColumnDirection
{
    /// <summary>Both reads and writes.</summary>
    Any,

    /// <summary>Reads only.</summary>
    Read,

    /// <summary>Writes only.</summary>
    Write,
}
