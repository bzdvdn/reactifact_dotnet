namespace Reactifact.AI;

/// <summary>Decorator applying timeout, retry with exponential backoff and pacing to an <see cref="IEmbedder"/>.</summary>
public sealed class ResilientEmbedder : IEmbedder
{
    private readonly IEmbedder _inner;
    private readonly SemaphoreSlim _paceGate = new(1, 1);
    private DateTimeOffset _nextStart = DateTimeOffset.MinValue;

    /// <summary>Wraps an embedder with resilience options.</summary>
    public ResilientEmbedder(
        IEmbedder inner,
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

    /// <summary>The wrapped embedder.</summary>
    public IEmbedder Inner => _inner;

    /// <summary>Per-call timeout.</summary>
    public TimeSpan Timeout { get; }

    /// <summary>Maximum attempts per embedding call.</summary>
    public int RetryAttempts { get; }

    /// <summary>Base delay before the first retry.</summary>
    public TimeSpan RetryBackoff { get; }

    /// <summary>Minimum spacing between call starts.</summary>
    public TimeSpan MinInterval { get; }

    /// <inheritdoc />
    public async ValueTask<EmbeddingResponse> EmbedAsync(
        EmbeddingRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        for (var attempt = 1; ; attempt++)
        {
            await WaitForSlotAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                if (Timeout > TimeSpan.Zero && Timeout != System.Threading.Timeout.InfiniteTimeSpan)
                {
                    timeout.CancelAfter(Timeout);
                }
                return await _inner.EmbedAsync(request, timeout.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (attempt < RetryAttempts && ShouldRetry(ex, cancellationToken))
            {
                var multiplier = Math.Pow(2, Math.Max(0, attempt - 1));
                var delayMs = RetryBackoff.TotalMilliseconds * multiplier;
                if (delayMs > 0)
                {
                    var delay = delayMs >= TimeSpan.MaxValue.TotalMilliseconds
                        ? TimeSpan.MaxValue
                        : TimeSpan.FromMilliseconds(delayMs);
                    await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
                }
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
