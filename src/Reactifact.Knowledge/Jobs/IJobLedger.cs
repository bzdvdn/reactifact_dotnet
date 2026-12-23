namespace Reactifact.Knowledge;

/// <summary>Claim/dedupe and history storage for knowledge ingest jobs.</summary>
public interface IJobLedger
{
    /// <summary>Creates a queued job, or returns null when one is already active for the source.</summary>
    ValueTask<JobRecord?> EnqueueAsync(IngestSpec spec, CancellationToken cancellationToken = default);
    /// <summary>Moves a queued job to running; returns null when another worker claimed it.</summary>
    ValueTask<JobRecord?> ClaimAsync(string jobId, string worker, CancellationToken cancellationToken = default);
    /// <summary>Updates the job heartbeat timestamp.</summary>
    ValueTask HeartbeatAsync(string jobId, CancellationToken cancellationToken = default);
    /// <summary>Marks the job finished with the report status and stats.</summary>
    ValueTask FinishAsync(string jobId, IngestReport report, CancellationToken cancellationToken = default);
    /// <summary>Marks the job failed.</summary>
    ValueTask FailAsync(string jobId, string error, string kind, CancellationToken cancellationToken = default);
    /// <summary>Requests cooperative cancellation.</summary>
    ValueTask CancelAsync(string jobId, CancellationToken cancellationToken = default);
    /// <summary>Marks the job cancelled with a reason.</summary>
    ValueTask CancelledAsync(string jobId, string reason = "cancelled", CancellationToken cancellationToken = default);
    /// <summary>Reads one job by id.</summary>
    ValueTask<JobRecord?> GetAsync(string jobId, CancellationToken cancellationToken = default);
    /// <summary>Returns the active (queued/running) job for a source, if any.</summary>
    ValueTask<JobRecord?> ActiveAsync(string sourceId, CancellationToken cancellationToken = default);
    /// <summary>Lists jobs newest first with optional source/status filters.</summary>
    ValueTask<IReadOnlyList<JobRecord>> ListAsync(string? sourceId = null, string? status = null, int limit = 50, CancellationToken cancellationToken = default);
}
