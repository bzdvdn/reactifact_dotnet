using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Reactifact;

namespace Reactifact.Hosting;

/// <summary>
/// Optional hosted relay for committed outbox actions: periodically scans the
/// session store, takes a per-session lock when available, drains pending
/// actions through the application's configured dispatcher and saves with
/// optimistic concurrency. Delivery is at-least-once; dispatchers must be
/// idempotent on <see cref="PendingAction.IdempotencyKey"/>.
/// </summary>
public sealed class ReactifactOutboxWorker : BackgroundService
{
    private readonly Application _application;
    private readonly ReactifactOutboxWorkerOptions _options;
    private readonly ISessionStore _store;
    private readonly IServiceProvider _services;
    private readonly ILogger<ReactifactOutboxWorker> _logger;

    /// <summary>Creates the hosted outbox worker.</summary>
    public ReactifactOutboxWorker(
        Application application,
        IOptions<ReactifactOutboxWorkerOptions> options,
        IServiceProvider services)
    {
        _application = application ?? throw new ArgumentNullException(nameof(application));
        _options = options?.Value ?? throw new ArgumentNullException(nameof(options));
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _logger = services.GetService<ILogger<ReactifactOutboxWorker>>()
                  ?? NullLogger<ReactifactOutboxWorker>.Instance;
        _options.Validate();
        _store = _options.Store
                 ?? services.GetService<ISessionStore>()
                 ?? throw new InvalidOperationException(
                     "ReactifactOutboxWorkerOptions.Store is not configured and no ISessionStore is registered.");
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await PollOnceAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "outbox worker poll failed");
            }
            try
            {
                await Task.Delay(_options.PollInterval, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    /// <summary>Scans sessions once and processes those with pending outbox actions.</summary>
    public async Task<int> PollOnceAsync(CancellationToken cancellationToken = default)
    {
        IReadOnlyList<string> sessions;
        if (_store is IAsyncSessionStore asyncStore)
        {
            sessions = await asyncStore.ListAsync(cancellationToken).ConfigureAwait(false);
        }
        else
        {
            sessions = await Task.Run(_store.List, cancellationToken).ConfigureAwait(false);
        }
        if (sessions.Count == 0)
        {
            return 0;
        }
        var processed = 0;
        await Parallel.ForEachAsync(
            sessions,
            new ParallelOptions
            {
                MaxDegreeOfParallelism = _options.MaxConcurrentSessions,
                CancellationToken = cancellationToken,
            },
            async (sessionId, token) =>
            {
                var count = await ProcessSessionAsync(sessionId, token).ConfigureAwait(false);
                if (count > 0)
                {
                    Interlocked.Add(ref processed, count);
                }
            }).ConfigureAwait(false);
        return processed;
    }

    private async Task<int> ProcessSessionAsync(string sessionId, CancellationToken cancellationToken)
    {
        IAsyncDisposable? sessionLock = null;
        if (_store is ISessionLockProvider lockProvider)
        {
            sessionLock = await lockProvider.AcquireLockAsync(sessionId, cancellationToken).ConfigureAwait(false);
        }
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(_options.SessionTimeout);
            var token = timeout.Token;
            Context? context;
            long? expectedRevision = null;
            if (_store is IAsyncConcurrentSessionStore concurrent)
            {
                var loaded = await concurrent.LoadVersionedAsync(sessionId, token).ConfigureAwait(false);
                context = loaded.Context;
                expectedRevision = loaded.Revision;
            }
            else if (_store is IAsyncSessionStore asyncStore)
            {
                context = await asyncStore.LoadAsync(sessionId, token).ConfigureAwait(false);
            }
            else
            {
                context = await Task.Run(() => _store.Load(sessionId), token).ConfigureAwait(false);
            }
            if (context is null || context.PendingActions().Count == 0)
            {
                return 0;
            }

            var processed = 0;
            Exception? flushError = null;
            try
            {
                processed = await _application.FlushPendingActionsAsync(context, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                // Failed/attempt fields were mutated on the context; persist them below.
                flushError = ex;
            }

            if (_store is IAsyncConcurrentSessionStore concurrentStore)
            {
                var (saved, _) = await concurrentStore
                    .TrySaveAsync(sessionId, context, expectedRevision, token).ConfigureAwait(false);
                if (!saved)
                {
                    _logger.LogWarning(
                        "outbox worker save conflict session={SessionId}; retrying on a later poll", sessionId);
                    return 0;
                }
            }
            else if (_store is IAsyncSessionStore asyncStore)
            {
                await asyncStore.SaveAsync(sessionId, context, token).ConfigureAwait(false);
            }
            else
            {
                await Task.Run(() => _store.Save(sessionId, context), token).ConfigureAwait(false);
            }

            if (processed > 0)
            {
                _logger.LogInformation(
                    "outbox worker flushed session={SessionId} actions={Count}", sessionId, processed);
            }
            if (flushError is not null)
            {
                _logger.LogError(flushError, "outbox worker dispatch failed session={SessionId}", sessionId);
            }
            return processed;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "outbox worker session failed session={SessionId}", sessionId);
            return 0;
        }
        finally
        {
            if (sessionLock is not null)
            {
                await sessionLock.DisposeAsync().ConfigureAwait(false);
            }
        }
    }
}
