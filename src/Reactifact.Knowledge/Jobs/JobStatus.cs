namespace Reactifact.Knowledge;

/// <summary>Lifecycle status of a ledger job (distinct from <see cref="IngestStatus"/>, which describes one run).</summary>
public enum JobStatus
{
    /// <summary>Waiting for a worker to claim the job.</summary>
    Queued,
    /// <summary>Currently claimed and executing.</summary>
    Running,
    /// <summary>Finished successfully.</summary>
    Ok,
    /// <summary>Finished with some failed documents.</summary>
    Partial,
    /// <summary>Finished with an error.</summary>
    Failed,
    /// <summary>Cooperatively cancelled.</summary>
    Cancelled,
    /// <summary>Skipped because another active job owns the source.</summary>
    Skipped,
}
