using System.Runtime.CompilerServices;

namespace Reactifact.AI;

/// <summary>
/// Decorator applying timeout, retry with exponential backoff and minimum
/// request spacing (pacing) to an <see cref="ILLMProvider"/>.
/// </summary>
public sealed class ResilientLLMProvider : ILLMProvider
{
    private readonly ILLMProvider _inner;
    private readonly SemaphoreSlim _paceGate = new(1, 1);
    private DateTimeOffset _nextStart = DateTimeOffset.MinValue;

    /// <summary>Wraps a provider with resilience options.</summary>
    /// <param name="inner">Provider being wrapped.</param>
    /// <param name="timeout">Per-call timeout; zero or infinite disables it.</param>
    /// <param name="retryAttempts">Maximum attempts per completion (at least 1).</param>
    /// <param name="retryBackoff">Base delay before the first retry; grows exponentially.</param>
    /// <param name="minInterval">Minimum spacing between call starts; zero disables pacing.</param>
    public ResilientLLMProvider(
        ILLMProvider inner,
        TimeSpan timeout,
        int retryAttempts = 1,
        TimeSpan retryBackoff = default,
        TimeSpan minInterval = default)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        if (retryAttempts < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(retryAttempts), "retryAttempts must be at least 1");
        }
        if (retryBackoff < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(retryBackoff), "retryBackoff must be non-negative");
        }
        if (minInterval < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(minInterval), "minInterval must be non-negative");
        }
        Timeout = timeout;
        RetryAttempts = retryAttempts;
        RetryBackoff = retryBackoff;
        MinInterval = minInterval;
    }

    /// <summary>The wrapped provider.</summary>
    public ILLMProvider Inner => _inner;

    /// <summary>Per-call timeout.</summary>
    public TimeSpan Timeout { get; }

    /// <summary>Maximum attempts per completion.</summary>
    public int RetryAttempts { get; }

    /// <summary>Base delay before the first retry.</summary>
    public TimeSpan RetryBackoff { get; }

    /// <summary>Minimum spacing between call starts.</summary>
    public TimeSpan MinInterval { get; }

    /// <inheritdoc />
    public async ValueTask<LLMResponse> CompleteAsync(
        LLMRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        for (var attempt = 1; ; attempt++)
        {
            await WaitForSlotAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                using var timeout = CreateTimeout(cancellationToken);
                return await _inner.CompleteAsync(request, timeout.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (attempt < RetryAttempts && ShouldRetry(ex, cancellationToken))
            {
                var delay = DelayBeforeRetry(attempt);
                if (delay > TimeSpan.Zero)
                {
                    await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
                }
            }
        }
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<LLMStreamEvent> StreamAsync(
        LLMRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var attempt = 1;
        while (true)
        {
            await WaitForSlotAsync(cancellationToken).ConfigureAwait(false);
            var retry = false;
            using (var timeout = CreateTimeout(cancellationToken))
            {
                await using (var enumerator = _inner
                                 .StreamAsync(request, timeout.Token)
                                 .GetAsyncEnumerator(timeout.Token))
                {
                    var yielded = false;
                    while (true)
                    {
                        LLMStreamEvent current = default!;
                        bool moved;
                        try
                        {
                            moved = await enumerator.MoveNextAsync().ConfigureAwait(false);
                            if (moved)
                            {
                                current = enumerator.Current;
                            }
                        }
                        catch (Exception ex) when (!yielded && attempt < RetryAttempts && ShouldRetry(ex, cancellationToken))
                        {
                            retry = true;
                            break;
                        }
                        if (!moved)
                        {
                            yield break;
                        }
                        yielded = true;
                        yield return current;
                    }
                }
            }
            if (!retry)
            {
                yield break;
            }
            attempt++;
            var delay = DelayBeforeRetry(attempt - 1);
            if (delay > TimeSpan.Zero)
            {
                await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private async Task WaitForSlotAsync(CancellationToken cancellationToken)
    {
        if (MinInterval <= TimeSpan.Zero)
        {
            return;
        }
        await _paceGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var now = DateTimeOffset.UtcNow;
            if (_nextStart > now)
            {
                await Task.Delay(_nextStart - now, cancellationToken).ConfigureAwait(false);
                now = DateTimeOffset.UtcNow;
            }
            _nextStart = now + MinInterval;
        }
        finally
        {
            _paceGate.Release();
        }
    }

    private CancellationTokenSource CreateTimeout(CancellationToken cancellationToken)
    {
        var source = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        if (Timeout > TimeSpan.Zero && Timeout != System.Threading.Timeout.InfiniteTimeSpan)
        {
            source.CancelAfter(Timeout);
        }
        return source;
    }

    private TimeSpan DelayBeforeRetry(int failedAttempt)
    {
        if (RetryBackoff <= TimeSpan.Zero)
        {
            return TimeSpan.Zero;
        }
        var multiplier = Math.Pow(2, Math.Max(0, failedAttempt - 1));
        var milliseconds = RetryBackoff.TotalMilliseconds * multiplier;
        return milliseconds >= TimeSpan.MaxValue.TotalMilliseconds
            ? TimeSpan.MaxValue
            : TimeSpan.FromMilliseconds(milliseconds);
    }

    private static bool ShouldRetry(Exception exception, CancellationToken callerToken)
    {
        if (exception is OperationCanceledException)
        {
            return !callerToken.IsCancellationRequested;
        }
        return exception switch
        {
            LLMProviderException provider => provider.Retryable,
            HttpRequestException => true,
            IOException => true,
            TimeoutException => true,
            _ => false,
        };
    }
}
