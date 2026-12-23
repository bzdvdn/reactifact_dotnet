namespace Reactifact.Knowledge;

/// <summary>Offload policy for blocking parsers and IO.</summary>
public sealed record OffloadPolicy
{
    /// <summary>Default policy: parsers and IO run on the thread pool.</summary>
    public static OffloadPolicy Default { get; } = new();
    /// <summary>Scheduling mode for parsers/extractors.</summary>
    public OffloadMode Parsers { get; init; } = OffloadMode.Thread;
    /// <summary>Scheduling mode for blocking IO.</summary>
    public OffloadMode Io { get; init; } = OffloadMode.Thread;
    /// <summary>Optional timeout applied to offloaded work.</summary>
    public TimeSpan? Timeout { get; init; }

    /// <summary>Runs synchronous work according to the mode.</summary>
    public async ValueTask<T> RunAsync<T>(OffloadMode mode, Func<T> work, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(work);
        if (mode == OffloadMode.Inline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return work();
        }
        return await RunAsync(mode, _ => ValueTask.FromResult(work()), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Runs asynchronous work according to the mode (thread mode still isolates blocking sections).</summary>
    public async ValueTask<T> RunAsync<T>(
        OffloadMode mode,
        Func<CancellationToken, ValueTask<T>> work,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(work);
        if (Timeout is { } configured && configured <= TimeSpan.Zero)
        {
            throw new ConfigException("OffloadPolicy.timeout must be > 0");
        }
        if (mode == OffloadMode.Inline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return await work(cancellationToken).ConfigureAwait(false);
        }
        var timeout = Timeout is { } limit
            ? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken)
            : null;
        if (timeout is not null && Timeout is { } duration)
        {
            timeout.CancelAfter(duration);
        }
        var token = timeout?.Token ?? cancellationToken;
        try
        {
            var task = Task.Run(async () => await work(token).ConfigureAwait(false), token);
            if (Timeout is { } timeoutLimit)
            {
                return await task.WaitAsync(timeoutLimit, cancellationToken).ConfigureAwait(false);
            }
            return await task.ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (timeout is not null && timeout.IsCancellationRequested &&
                                                 !cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"offloaded work exceeded timeout {Timeout}");
        }
        finally
        {
            timeout?.Dispose();
        }
    }
}
