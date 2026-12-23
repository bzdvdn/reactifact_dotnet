namespace Reactifact.Knowledge;

/// <summary>Lifecycle status of one knowledge ingest run.</summary>
public enum IngestStatus
{
    /// <summary>Run completed with no failed documents.</summary>
    Ok,
    /// <summary>Some documents failed while others were ingested.</summary>
    Partial,
    /// <summary>The run failed or every document failed.</summary>
    Failed,
    /// <summary>Run was skipped because another run holds the source.</summary>
    Skipped,
}
