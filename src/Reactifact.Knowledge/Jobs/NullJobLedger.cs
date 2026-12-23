namespace Reactifact.Knowledge;

/// <summary>Ledger that records no history and performs no deduplication (tests and one-off runs).</summary>
public sealed class NullJobLedger : IJobLedger
{
    /// <summary>Shared stateless instance.</summary>
    public static NullJobLedger Instance { get; } = new();

    /// <inheritdoc />
    public ValueTask<JobRecord?> EnqueueAsync(IngestSpec spec, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(spec);
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult<JobRecord?>(new JobRecord
        {
            Id = Guid.NewGuid().ToString("N"),
            SourceId = spec.SourceId,
            Status = JobStatus.Queued,
            EnqueuedAt = DateTimeOffset.UtcNow,
        });
    }

    /// <inheritdoc />
    public ValueTask<JobRecord?> ClaimAsync(string jobId, string worker, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(jobId);
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult<JobRecord?>(new JobRecord
        {
            Id = jobId,
            Status = JobStatus.Running,
            StartedAt = DateTimeOffset.UtcNow,
            Worker = worker,
        });
    }

    /// <inheritdoc />
    public ValueTask HeartbeatAsync(string jobId, CancellationToken cancellationToken = default) => ValueTask.CompletedTask;

    /// <inheritdoc />
    public ValueTask FinishAsync(string jobId, IngestReport report, CancellationToken cancellationToken = default) => ValueTask.CompletedTask;

    /// <inheritdoc />
    public ValueTask FailAsync(string jobId, string error, string kind, CancellationToken cancellationToken = default) => ValueTask.CompletedTask;

    /// <inheritdoc />
    public ValueTask CancelAsync(string jobId, CancellationToken cancellationToken = default) => ValueTask.CompletedTask;

    /// <inheritdoc />
    public ValueTask CancelledAsync(string jobId, string reason = "cancelled", CancellationToken cancellationToken = default) => ValueTask.CompletedTask;

    /// <inheritdoc />
    public ValueTask<JobRecord?> GetAsync(string jobId, CancellationToken cancellationToken = default) => ValueTask.FromResult<JobRecord?>(null);

    /// <inheritdoc />
    public ValueTask<JobRecord?> ActiveAsync(string sourceId, CancellationToken cancellationToken = default) => ValueTask.FromResult<JobRecord?>(null);

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<JobRecord>> ListAsync(string? sourceId = null, string? status = null, int limit = 50, CancellationToken cancellationToken = default) =>
        ValueTask.FromResult<IReadOnlyList<JobRecord>>([]);
}
