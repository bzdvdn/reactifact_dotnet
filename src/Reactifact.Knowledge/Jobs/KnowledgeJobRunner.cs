using Microsoft.Extensions.Logging;

namespace Reactifact.Knowledge;

/// <summary>Queue-agnostic ingest runner: claims jobs in a ledger and runs registered pipelines.</summary>
public static class KnowledgeJobRunner
{
    private static readonly TimeSpan BackgroundShutdownGrace = TimeSpan.FromSeconds(5);

    /// <summary>Runs specs against the ledger, claiming each in the ledger.</summary>
    /// <param name="specs">Pipelines to run; results preserve spec order.</param>
    /// <param name="registry">Builds a pipeline for each source id.</param>
    /// <param name="ledger">Optional job ledger; <see cref="NullJobLedger"/> when null.</param>
    /// <param name="worker">Worker id recorded in the ledger.</param>
    /// <param name="heartbeatEvery">Heartbeat interval (default 10 seconds).</param>
    /// <param name="cancelPoll">Cancellation polling interval (default 5 seconds).</param>
    /// <param name="cancellationToken">Cancellation for the runner and pipelines.</param>
    /// <param name="maxConcurrency">Maximum specs executed in parallel (default 1).</param>
    /// <param name="ledgerCallTimeout">Timeout for each individual ledger call (default 30 seconds).</param>
    public static async Task<IReadOnlyList<IngestReport>> RunSpecsAsync(
        IReadOnlyList<IngestSpec> specs,
        IPipelineRegistry registry,
        IJobLedger? ledger = null,
        string worker = "",
        TimeSpan? heartbeatEvery = null,
        TimeSpan? cancelPoll = null,
        CancellationToken cancellationToken = default,
        int maxConcurrency = 1,
        TimeSpan? ledgerCallTimeout = null)
    {
        ArgumentNullException.ThrowIfNull(specs);
        ArgumentNullException.ThrowIfNull(registry);
        var activeLedger = ledger ?? NullJobLedger.Instance;
        var heartbeat = heartbeatEvery ?? TimeSpan.FromSeconds(10);
        var poll = cancelPoll ?? TimeSpan.FromSeconds(5);
        var ledgerTimeout = ledgerCallTimeout ?? TimeSpan.FromSeconds(30);
        if (heartbeat <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(heartbeatEvery), "heartbeatEvery must be positive");
        }
        if (poll <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(cancelPoll), "cancelPoll must be positive");
        }
        if (maxConcurrency < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(maxConcurrency), "maxConcurrency must be >= 1");
        }
        if (ledgerTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(ledgerCallTimeout), "ledgerCallTimeout must be positive");
        }
        if (maxConcurrency == 1 || specs.Count <= 1)
        {
            var sequential = new List<IngestReport>(specs.Count);
            foreach (var spec in specs)
            {
                sequential.Add(await RunOneAsync(
                    spec, registry, activeLedger, worker, heartbeat, poll, ledgerTimeout, cancellationToken)
                    .ConfigureAwait(false));
            }
            return sequential;
        }

        var reports = new IngestReport[specs.Count];
        using var gate = new SemaphoreSlim(maxConcurrency, maxConcurrency);
        var tasks = new Task[specs.Count];
        for (var i = 0; i < specs.Count; i++)
        {
            var index = i;
            var spec = specs[i];
            tasks[i] = RunOneGuardedAsync();
            async Task RunOneGuardedAsync()
            {
                await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    reports[index] = await RunOneAsync(
                        spec, registry, activeLedger, worker, heartbeat, poll, ledgerTimeout, cancellationToken)
                        .ConfigureAwait(false);
                }
                finally
                {
                    gate.Release();
                }
            }
        }
        await Task.WhenAll(tasks).ConfigureAwait(false);
        return reports;
    }

    private static async Task<IngestReport> RunOneAsync(
        IngestSpec spec,
        IPipelineRegistry registry,
        IJobLedger ledger,
        string worker,
        TimeSpan heartbeatEvery,
        TimeSpan cancelPoll,
        TimeSpan ledgerTimeout,
        CancellationToken cancellationToken)
    {
        var logger = ReactifactLog.CreateLogger("Reactifact.Knowledge.Jobs");
        var record = await CallLedgerAsync(
            ct => ledger.EnqueueAsync(spec, ct), ledgerTimeout, cancellationToken).ConfigureAwait(false);
        if (record is null)
        {
            logger.LogInformation("knowledge: {SourceId} already running, skipping", spec.SourceId);
            return Skipped(spec.SourceId, "already running");
        }
        var claimed = await CallLedgerAsync(
            ct => ledger.ClaimAsync(record.Id, worker, ct), ledgerTimeout, cancellationToken).ConfigureAwait(false);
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
                    await CallLedgerAsync(
                        ct => ledger.HeartbeatAsync(record.Id, ct), ledgerTimeout, stop.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (stop.IsCancellationRequested)
                {
                    return;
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
                    current = await CallLedgerAsync(
                        ct => ledger.GetAsync(record.Id, ct), ledgerTimeout, stop.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (stop.IsCancellationRequested)
                {
                    return;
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
            await CallLedgerAsync(
                ct => ledger.FinishAsync(record.Id, report, ct), ledgerTimeout, CancellationToken.None)
                .ConfigureAwait(false);
            return report;
        }
        catch (Exception ex) when (ex is IngestCancelledException ||
                                   (ex is OperationCanceledException && linked.IsCancellationRequested && !cancellationToken.IsCancellationRequested))
        {
            var reason = string.IsNullOrWhiteSpace(ex.Message) ? "cancelled" : ex.Message;
            await TryFinalizeAsync(
                () => CallLedgerAsync(
                    ct => ledger.CancelledAsync(record.Id, reason, ct), ledgerTimeout, CancellationToken.None),
                logger, record.Id, "cancelled").ConfigureAwait(false);
            return Skipped(spec.SourceId, "cancelled");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            await TryFinalizeAsync(
                () => CallLedgerAsync(
                    ct => ledger.FailAsync(
                        record.Id,
                        "OperationCanceledException: cancelled",
                        FailureKind.Permanent.ToWireValue(),
                        ct),
                    ledgerTimeout,
                    CancellationToken.None),
                logger, record.Id, "fail").ConfigureAwait(false);
            throw;
        }
        catch (Exception ex)
        {
            var kind = JobFailureClassifier.Classify(ex);
            logger.LogError(ex, "knowledge: {SourceId} failed ({Kind})", spec.SourceId, kind.ToWireValue());
            await TryFinalizeAsync(
                () => CallLedgerAsync(
                    ct => ledger.FailAsync(
                        record.Id,
                        $"{ex.GetType().Name}: {ex.Message}",
                        kind.ToWireValue(),
                        ct),
                    ledgerTimeout,
                    CancellationToken.None),
                logger, record.Id, "fail").ConfigureAwait(false);
            return new IngestReport
            {
                SourceId = spec.SourceId,
                Error = $"{ex.GetType().Name}: {ex.Message}",
            };
        }
        finally
        {
            stop.Cancel();
            var background = Task.WhenAll(heartbeatLoop, cancelWatch);
            try
            {
                await background.WaitAsync(BackgroundShutdownGrace).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                // A ledger call that ignores its token must not hang job completion;
                // keep observing the detached loops so faults are not unobserved.
                _ = background.ContinueWith(
                    static task => _ = task.Exception,
                    CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);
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

    private static async Task TryFinalizeAsync(
        Func<ValueTask> finalize,
        ILogger logger,
        string jobId,
        string operation)
    {
        try
        {
            await finalize().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "knowledge: ledger {Operation} failed job={JobId}", operation, jobId);
        }
    }

    private static async ValueTask<T> CallLedgerAsync<T>(
        Func<CancellationToken, ValueTask<T>> call,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(timeout);
        try
        {
            return await call(timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"knowledge ledger call exceeded {timeout}");
        }
    }

    private static async ValueTask CallLedgerAsync(
        Func<CancellationToken, ValueTask> call,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(timeout);
        try
        {
            await call(timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"knowledge ledger call exceeded {timeout}");
        }
    }

    private static IngestReport Skipped(string sourceId, string reason) => new()
    {
        SourceId = sourceId,
        Skipped = true,
        Reason = reason,
    };
}
