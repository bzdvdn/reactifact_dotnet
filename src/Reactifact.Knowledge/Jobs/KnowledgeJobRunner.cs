using Microsoft.Extensions.Logging;

namespace Reactifact.Knowledge;

/// <summary>Queue-agnostic ingest runner: claims jobs in a ledger and runs registered pipelines.</summary>
public static class KnowledgeJobRunner
{
    /// <summary>Runs specs sequentially, claiming each in the ledger.</summary>
    public static async Task<IReadOnlyList<IngestReport>> RunSpecsAsync(
        IReadOnlyList<IngestSpec> specs,
        IPipelineRegistry registry,
        IJobLedger? ledger = null,
        string worker = "",
        TimeSpan? heartbeatEvery = null,
        TimeSpan? cancelPoll = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(specs);
        ArgumentNullException.ThrowIfNull(registry);
        var activeLedger = ledger ?? NullJobLedger.Instance;
        var heartbeat = heartbeatEvery ?? TimeSpan.FromSeconds(10);
        var poll = cancelPoll ?? TimeSpan.FromSeconds(5);
        if (heartbeat <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(heartbeatEvery), "heartbeatEvery must be positive");
        }
        if (poll <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(cancelPoll), "cancelPoll must be positive");
        }
        var reports = new List<IngestReport>(specs.Count);
        foreach (var spec in specs)
        {
            reports.Add(await RunOneAsync(spec, registry, activeLedger, worker, heartbeat, poll, cancellationToken)
                .ConfigureAwait(false));
        }
        return reports;
    }

    private static async Task<IngestReport> RunOneAsync(
        IngestSpec spec,
        IPipelineRegistry registry,
        IJobLedger ledger,
        string worker,
        TimeSpan heartbeatEvery,
        TimeSpan cancelPoll,
        CancellationToken cancellationToken)
    {
        var logger = ReactifactLog.CreateLogger("Reactifact.Knowledge.Jobs");
        var record = await ledger.EnqueueAsync(spec, cancellationToken).ConfigureAwait(false);
        if (record is null)
        {
            logger.LogInformation("knowledge: {SourceId} already running, skipping", spec.SourceId);
            return Skipped(spec.SourceId, "already running");
        }
        var claimed = await ledger.ClaimAsync(record.Id, worker, cancellationToken).ConfigureAwait(false);
        if (claimed is null)
        {
            logger.LogInformation("knowledge: {SourceId} claimed by another worker", spec.SourceId);
            return Skipped(spec.SourceId, "already running");
        }
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        using var stop = new CancellationTokenSource();
        var heartbeatLoop = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(heartbeatEvery, stop.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                try
                {
                    await ledger.HeartbeatAsync(record.Id, CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    logger.LogWarning(ex, "knowledge: heartbeat failed job={JobId}", record.Id);
                }
            }
        });
        var cancelWatch = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(cancelPoll, stop.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                JobRecord? current;
                try
                {
                    current = await ledger.GetAsync(record.Id, CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    logger.LogWarning(ex, "knowledge: cancellation poll failed job={JobId}", record.Id);
                    continue;
                }
                if (current?.CancelRequested == true)
                {
                    linked.Cancel();
                    return;
                }
            }
        });
        KnowledgePipeline? pipeline = null;
        try
        {
            pipeline = registry.Build(spec.SourceId);
            var report = await pipeline.RunAsync(
                incremental: spec.Incremental,
                statePath: spec.StatePath,
                batchSize: spec.BatchSize,
                cancellationToken: linked.Token).ConfigureAwait(false);
            await ledger.FinishAsync(record.Id, report, CancellationToken.None).ConfigureAwait(false);
            return report;
        }
        catch (Exception ex) when (ex is IngestCancelledException ||
                                   (ex is OperationCanceledException && linked.IsCancellationRequested && !cancellationToken.IsCancellationRequested))
        {
            var reason = string.IsNullOrWhiteSpace(ex.Message) ? "cancelled" : ex.Message;
            await ledger.CancelledAsync(record.Id, reason, CancellationToken.None).ConfigureAwait(false);
            return Skipped(spec.SourceId, "cancelled");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            await ledger.FailAsync(record.Id, "OperationCanceledException: cancelled", FailureKind.Permanent.ToWireValue(), CancellationToken.None)
                .ConfigureAwait(false);
            throw;
        }
        catch (Exception ex)
        {
            var kind = JobFailureClassifier.Classify(ex);
            logger.LogError(ex, "knowledge: {SourceId} failed ({Kind})", spec.SourceId, kind.ToWireValue());
            await ledger.FailAsync(record.Id, $"{ex.GetType().Name}: {ex.Message}", kind.ToWireValue(), CancellationToken.None)
                .ConfigureAwait(false);
            return new IngestReport
            {
                SourceId = spec.SourceId,
                Error = $"{ex.GetType().Name}: {ex.Message}",
            };
        }
        finally
        {
            stop.Cancel();
            try
            {
                await Task.WhenAll(heartbeatLoop, cancelWatch).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // Worker loops are best-effort; the job outcome is already recorded.
            }
            if (pipeline?.Connector is IDisposable disposable)
            {
                try
                {
                    disposable.Dispose();
                }
                catch (Exception)
                {
                    // Connector cleanup is best-effort.
                }
            }
        }
    }

    private static IngestReport Skipped(string sourceId, string reason) => new()
    {
        SourceId = sourceId,
        Skipped = true,
        Reason = reason,
    };
}
