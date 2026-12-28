using System.Threading.Channels;

namespace Reactifact;

/// <summary>
/// Async trace writer that queues finished traces and persists them on a
/// background worker so trace storage stays off the turn latency path; the
/// <c>background</c> constructor flag false forwards saves directly.
/// </summary>
public sealed class BackgroundTraceStore : IAsyncTraceStore, IAsyncDisposable
{
    private sealed record Work(RunTrace? Trace, TaskCompletionSource? Flushed);

    private readonly ITraceStore _inner;
    private readonly bool _background;
    private readonly Channel<Work> _queue;
    private readonly CancellationTokenSource _cts = new();
    private readonly Task? _loop;
    private int _completed;

    /// <summary>Creates a background writer over <paramref name="inner"/>.</summary>
    /// <param name="inner">Underlying trace store used for writes and reads.</param>
    /// <param name="queueCapacity">Bounded queue capacity (default 256).</param>
    /// <param name="background">Queue writes in the background (false forwards directly).</param>
    public BackgroundTraceStore(ITraceStore inner, int queueCapacity = 256, bool background = true)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        if (queueCapacity < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(queueCapacity), "queueCapacity must be >= 1");
        }
        _background = background;
        _queue = Channel.CreateBounded<Work>(new BoundedChannelOptions(queueCapacity)
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.Wait,
        });
        if (_background)
        {
            _loop = Task.Run(() => ProcessAsync(_cts.Token), CancellationToken.None);
        }
        else
        {
            _queue.Writer.TryComplete();
        }
    }

    /// <summary>Underlying store (also used directly by dashboards for reads).</summary>
    public ITraceStore Inner => _inner;

    /// <summary>True when saves are queued to the background worker.</summary>
    public bool Background => _background;

    /// <inheritdoc />
    public async ValueTask SaveAsync(RunTrace trace, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(trace);
        if (!_background)
        {
            await _inner.SaveAsync(trace, cancellationToken).ConfigureAwait(false);
            return;
        }
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _completed) != 0, this);
        await _queue.Writer.WriteAsync(new Work(trace, null), cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public void Save(RunTrace trace)
    {
        ArgumentNullException.ThrowIfNull(trace);
        if (!_background)
        {
            _inner.Save(trace);
            return;
        }
        SaveAsync(trace).AsTask().GetAwaiter().GetResult();
    }

    /// <inheritdoc />
    public RunTrace? Latest() => _inner.Latest();

    /// <inheritdoc />
    public RunTrace? Get(string id) => _inner.Get(id);

    /// <inheritdoc />
    public IReadOnlyList<RunTrace> List() => _inner.List();

    /// <inheritdoc />
    public void Clear() => _inner.Clear();

    /// <inheritdoc />
    public ValueTask<RunTrace?> LatestAsync(CancellationToken cancellationToken = default) =>
        _inner.LatestAsync(cancellationToken);

    /// <inheritdoc />
    public ValueTask<RunTrace?> GetAsync(string id, CancellationToken cancellationToken = default) =>
        _inner.GetAsync(id, cancellationToken);

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<RunTrace>> ListAsync(CancellationToken cancellationToken = default) =>
        _inner.ListAsync(cancellationToken);

    /// <inheritdoc />
    public ValueTask ClearAsync(CancellationToken cancellationToken = default) =>
        _inner.ClearAsync(cancellationToken);

    /// <summary>Waits until every trace queued before this call has been persisted.</summary>
    public async Task FlushAsync(CancellationToken cancellationToken = default)
    {
        if (!_background || _loop is null || _loop.IsCompleted)
        {
            return;
        }
        var flushed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await _queue.Writer.WriteAsync(new Work(null, flushed), cancellationToken).ConfigureAwait(false);
        await flushed.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _completed, 1) != 0)
        {
            return;
        }
        if (!_background || _loop is null)
        {
            _cts.Dispose();
            return;
        }
        _queue.Writer.TryComplete();
        try
        {
            await _loop.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            _cts.Cancel();
        }
        finally
        {
            _cts.Dispose();
        }
    }

    private async Task ProcessAsync(CancellationToken cancellationToken)
    {
        try
        {
            await foreach (var work in _queue.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
            {
                if (work.Trace is not null)
                {
                    try
                    {
                        await _inner.SaveAsync(work.Trace, cancellationToken).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        return;
                    }
                    catch (Exception)
                    {
                        // Trace persistence is best-effort; runtime also catches direct saves.
                    }
                }
                if (work.Flushed is not null)
                {
                    work.Flushed.TrySetResult();
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Shutdown.
        }
    }
}
