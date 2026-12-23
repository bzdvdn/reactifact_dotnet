using Microsoft.Extensions.Logging;

namespace Reactifact.Knowledge;

/// <summary>Single-flight background refresh loop for an in-process knowledge application.</summary>
public sealed class KnowledgeRefresher : IAsyncDisposable
{
    private readonly Func<CancellationToken, Task<object?>> _refresh;
    private readonly SemaphoreSlim _single = new(1, 1);
    private readonly TimeSpan _interval;
    private CancellationTokenSource? _loopCts;
    private Task? _loop;

    /// <summary>Creates a refresher over an async refresh callback.</summary>
    public KnowledgeRefresher(Func<CancellationToken, Task<object?>> refresh, TimeSpan? interval = null, bool runOnStart = true)
    {
        ArgumentNullException.ThrowIfNull(refresh);
        var resolved = interval ?? TimeSpan.Zero;
        if (resolved < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(interval), "interval must be >= 0");
        }
        _refresh = refresh;
        _interval = resolved;
        RunOnStart = runOnStart;
    }

    /// <summary>Whether a refresh call is currently in flight.</summary>
    public bool Running => _single.CurrentCount == 0;
    /// <summary>Whether the periodic loop is active.</summary>
    public bool Scheduled => _loop is { IsCompleted: false };
    /// <summary>Whether to run once immediately on start.</summary>
    public bool RunOnStart { get; }
    /// <summary>Interval between runs; zero runs only on startup.</summary>
    public TimeSpan Interval => _interval;
    /// <summary>Last successful result.</summary>
    public object? LastResult { get; private set; }
    /// <summary>Last loop error message, if any.</summary>
    public string? LastError { get; private set; }

    /// <summary>Runs one refresh, waiting for an in-flight one to complete first.</summary>
    public async Task<object?> RefreshAsync(CancellationToken cancellationToken = default)
    {
        await _single.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var result = await _refresh(cancellationToken).ConfigureAwait(false);
            LastResult = result;
            LastError = null;
            return result;
        }
        finally
        {
            _single.Release();
        }
    }

    /// <summary>Starts the background loop when configured.</summary>
    public void Start()
    {
        if (Scheduled || (!RunOnStart && _interval <= TimeSpan.Zero))
        {
            return;
        }
        _loopCts = new CancellationTokenSource();
        var token = _loopCts.Token;
        _loop = Task.Run(() => LoopAsync(token), CancellationToken.None);
    }

    /// <summary>Stops the loop; does not dispose the resources used by the callback.</summary>
    public async Task StopAsync()
    {
        var cts = _loopCts;
        var loop = _loop;
        _loopCts = null;
        _loop = null;
        if (cts is null || loop is null)
        {
            return;
        }
        cts.Cancel();
        try
        {
            await loop.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            cts.Dispose();
        }
    }

    /// <inheritdoc />
    public ValueTask DisposeAsync() => new(StopAsync());

    private async Task LoopAsync(CancellationToken cancellationToken)
    {
        if (RunOnStart)
        {
            await SafeRefreshAsync("startup", cancellationToken).ConfigureAwait(false);
        }
        if (_interval <= TimeSpan.Zero)
        {
            return;
        }
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(_interval, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            await SafeRefreshAsync("interval", cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task SafeRefreshAsync(string trigger, CancellationToken cancellationToken)
    {
        var logger = ReactifactLog.CreateLogger("Reactifact.Knowledge.Refresher");
        try
        {
            var result = await RefreshAsync(cancellationToken).ConfigureAwait(false);
            logger.LogInformation("knowledge refresh ({Trigger}) completed result={Result}", trigger, result);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            logger.LogError(ex, "knowledge refresh ({Trigger}) failed", trigger);
        }
    }
}
