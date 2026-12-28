namespace Reactifact;

/// <summary>Read-side trace dashboard limits (Python <c>TRACE_*</c> parity).</summary>
public sealed record TraceReadOptions
{
    /// <summary>Maximum spans returned by trace detail/API reads (default 500); 0/negative keeps the default.</summary>
    public int MaxDetailSpans { get; init; } = 500;

    /// <summary>Maximum spans used for Mermaid diagrams (default 200).</summary>
    public int MaxMermaidSpans { get; init; } = 200;

    /// <summary>Maximum provenance graph nodes rendered in Mermaid (default 120).</summary>
    public int MaxMermaidNodes { get; init; } = 120;

    /// <summary>Maximum provenance graph edges rendered in Mermaid (default 240).</summary>
    public int MaxMermaidEdges { get; init; } = 240;

    /// <summary>Maximum spans scanned per trace when extracting dashboard columns (default 1000).</summary>
    public int ColumnScanLimit { get; init; } = 1000;

    /// <summary>Maximum runs scanned per session for session summaries (default 50).</summary>
    public int MaxSessionRuns { get; init; } = 50;

    /// <summary>Maximum concurrent trace-store reads per dashboard service (default 2).</summary>
    public int MaxConcurrentReads { get; init; } = 2;

    /// <summary>Normalizes invalid values to safe defaults.</summary>
    public TraceReadOptions Normalize() => new()
    {
        MaxDetailSpans = MaxDetailSpans > 0 ? MaxDetailSpans : 500,
        MaxMermaidSpans = MaxMermaidSpans > 0 ? MaxMermaidSpans : 200,
        MaxMermaidNodes = MaxMermaidNodes > 0 ? MaxMermaidNodes : 120,
        MaxMermaidEdges = MaxMermaidEdges > 0 ? MaxMermaidEdges : 240,
        ColumnScanLimit = ColumnScanLimit > 0 ? ColumnScanLimit : 1000,
        MaxSessionRuns = MaxSessionRuns > 0 ? MaxSessionRuns : 50,
        MaxConcurrentReads = MaxConcurrentReads > 0 ? MaxConcurrentReads : 2,
    };
}
