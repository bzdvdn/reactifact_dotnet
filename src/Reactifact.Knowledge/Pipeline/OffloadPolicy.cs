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
            return work();
        }
        using var timeout = Timeout is { } limit && limit > TimeSpan.Zero
            ? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken)
            : null;
        timeout?.CancelAfter(Timeout!.Value);
        return await Task.Run(work, timeout?.Token ?? cancellationToken).ConfigureAwait(false);
    }
}
