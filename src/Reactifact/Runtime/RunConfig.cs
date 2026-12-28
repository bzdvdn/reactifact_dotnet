namespace Reactifact;

/// <summary>Execution settings owned by an <see cref="Application"/>.</summary>
public sealed record RunConfig
{
    /// <summary>Default budget for runs that do not pass an explicit budget.</summary>
    public Budget Budget { get; init; } = new();

    /// <summary>Default generation limit when neither budget nor call overrides it.</summary>
    public int MaxIterations { get; init; } = 100;

    /// <summary>Isolate node failures (count them, do not commit) instead of failing loud.</summary>
    public bool IsolateErrors { get; init; }

    /// <summary>Upper bound on concurrently executing nodes within one generation.</summary>
    public int MaxConcurrency { get; init; } = 1;

    /// <summary>Collect an in-memory <see cref="RunTrace"/> for each run.</summary>
    public bool Traces { get; init; }

    /// <summary>Optional store that receives finished traces; failures are ignored.</summary>
    public ITraceStore? TraceStore { get; init; }

    /// <summary>Optional best-effort exporters (for example Langfuse/OTLP) invoked after trace collection.</summary>
    public IReadOnlyList<ITraceExporter> TraceExporters { get; init; } = [];

    /// <summary>Optional live progress sink; callbacks are best-effort and never fail the run.</summary>
    public IProgress<ProgressEvent>? Progress { get; init; }

    /// <summary>Optional service provider for node collaborators (wrapped as fallback services of <see cref="Resources"/>).</summary>
    public IServiceProvider? Services { get; init; }

    /// <summary>Optional typed resources registry for the run (takes precedence over <see cref="Services"/>).</summary>
    public RuntimeResources? Resources { get; init; }

    /// <summary>
    /// Optional per-run resources factory. When set, each <see cref="Application.RunAsync(Context, Budget?, IProgress{ProgressEvent}?, CancellationToken)"/>
    /// builds fresh resources from <see cref="ResourceContext"/>, applies application overrides,
    /// and disposes the created resources when the run finishes.
    /// </summary>
    public Func<ResourceContext, RuntimeResources>? ResourcesFactory { get; init; }

    /// <summary>Maximum knowledge operations recorded per node span (0 disables the cap).</summary>
    public int MaxOperationsPerSpan { get; init; } = 50;

    /// <summary>Optional outbox dispatcher; without it committed actions stay pending.</summary>
    public IOutboxDispatcher? Dispatcher { get; init; }

    /// <summary>Optional retry/backoff policy for failed outbox dispatch attempts (default single attempt).</summary>
    public OutboxRetryPolicy? OutboxRetry { get; init; }

    /// <summary>Optional best-effort callback invoked after an outbox action exhausts its attempts and is marked failed.</summary>
    public Action<Artifact<PendingAction>, Exception>? OnDispatchError { get; init; }

    /// <summary>
    /// Maximum time the runtime waits for the trace store save when finishing a
    /// run (default 2 seconds). Saves are best-effort and never fail the run.
    /// </summary>
    public TimeSpan TraceSaveTimeout { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>Validates run configuration values, throwing early on invalid settings.</summary>
    public void Validate()
    {
        ArgumentNullException.ThrowIfNull(Budget);
        Budget.Validate();
        if (MaxIterations < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(MaxIterations), "MaxIterations must be >= 1");
        }
        if (MaxConcurrency < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(MaxConcurrency), "MaxConcurrency must be >= 1");
        }
        if (TraceSaveTimeout < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(TraceSaveTimeout), "TraceSaveTimeout must be >= zero");
        }
        if (MaxOperationsPerSpan < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(MaxOperationsPerSpan), "MaxOperationsPerSpan must be >= zero");
        }
        ArgumentNullException.ThrowIfNull(TraceExporters);
    }
}
