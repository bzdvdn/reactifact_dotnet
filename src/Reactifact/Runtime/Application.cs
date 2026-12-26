namespace Reactifact;

/// <summary>A compiled flow plus its run configuration; the executable surface.</summary>
public sealed class Application
{
    private readonly CompiledFlow _pipeline;
    private readonly RunConfig _config;
    private readonly RuntimeResources _resources;
    private readonly IReadOnlyList<KeyValuePair<Type, object>> _overrides;
    private readonly ResourceContext _resourceContext;

    internal Application(
        CompiledFlow pipeline,
        RunConfig? config,
        RuntimeResources? resources = null,
        IReadOnlyList<KeyValuePair<Type, object>>? overrides = null,
        ResourceContext? resourceContext = null)
    {
        _pipeline = pipeline;
        _config = config ?? new RunConfig();
        _config.Validate();
        _resources = resources ?? _config.Resources ?? new RuntimeResources(_config.Services);
        _resources.Freeze();
        _overrides = overrides?.ToArray() ?? [];
        _resourceContext = resourceContext ?? new ResourceContext();
    }

    /// <summary>The compiled flow definition snapshot.</summary>
    public CompiledFlow Pipeline => _pipeline;

    /// <summary>The configuration this application was created with.</summary>
    public RunConfig Config => _config;

    /// <summary>Per-run context passed to resource factories and trace metadata.</summary>
    public ResourceContext ResourceContext => _resourceContext;

    /// <summary>The runtime resources attached to this application.</summary>
    public RuntimeResources Resources => _resources;

    /// <summary>The flow name.</summary>
    public string Name => _pipeline.Name;

    /// <summary>Returns a copy of this application that uses the supplied typed resources.</summary>
    public Application WithResources(RuntimeResources resources)
    {
        ArgumentNullException.ThrowIfNull(resources);
        return new Application(_pipeline, _config, resources, _overrides, _resourceContext);
    }

    /// <summary>Returns a copy of this application that resolves services from the supplied provider.</summary>
    public Application WithServices(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        return new Application(_pipeline, _config, _resources.WithServices(services), _overrides, _resourceContext);
    }

    /// <summary>Returns a copy of this application that passes the supplied context to <see cref="RunConfig.ResourcesFactory"/>.</summary>
    public Application WithResourceContext(ResourceContext resourceContext)
    {
        ArgumentNullException.ThrowIfNull(resourceContext);
        return new Application(_pipeline, _config, _resources, _overrides, resourceContext);
    }

    /// <summary>Returns a copy of this application with outbox dispatch enabled through the supplied dispatcher.</summary>
    public Application WithDispatcher(IOutboxDispatcher dispatcher)
    {
        ArgumentNullException.ThrowIfNull(dispatcher);
        return new Application(_pipeline, CopyConfig(_config, dispatcher: dispatcher), _resources, _overrides, _resourceContext);
    }

    /// <summary>Returns a copy of this application with in-memory run tracing enabled or disabled.</summary>
    public Application WithTraces(bool enabled = true) =>
        new(_pipeline, CopyConfig(_config, traces: enabled), _resources, _overrides, _resourceContext);

    /// <summary>Returns a copy of this application that saves traces to the supplied store (enabling traces).</summary>
    public Application WithTraceStore(ITraceStore store)
    {
        ArgumentNullException.ThrowIfNull(store);
        return new Application(_pipeline, CopyConfig(_config, traceStore: store, traces: true), _resources, _overrides, _resourceContext);
    }

    private static RunConfig CopyConfig(
        RunConfig source,
        IOutboxDispatcher? dispatcher = null,
        bool? traces = null,
        ITraceStore? traceStore = null) => new()
        {
            Budget = source.Budget,
            MaxIterations = source.MaxIterations,
            IsolateErrors = source.IsolateErrors,
            MaxConcurrency = source.MaxConcurrency,
            Traces = traces ?? source.Traces,
            TraceStore = traceStore ?? source.TraceStore,
            Progress = source.Progress,
            Services = source.Services,
            Resources = source.Resources,
            ResourcesFactory = source.ResourcesFactory,
            Dispatcher = dispatcher ?? source.Dispatcher,
            OutboxRetry = source.OutboxRetry,
            OnDispatchError = source.OnDispatchError,
            TraceSaveTimeout = source.TraceSaveTimeout,
        };

    /// <summary>
    /// Returns a copy of this application where <typeparamref name="T"/> resolves
    /// to <paramref name="instance"/> before typed resources and fallback services.
    /// </summary>
    public Application Override<T>(T instance) where T : class
    {
        ArgumentNullException.ThrowIfNull(instance);
        var overrides = new List<KeyValuePair<Type, object>>(_overrides)
        {
            new(typeof(T), instance),
        };
        return new Application(_pipeline, _config, _resources, overrides, _resourceContext);
    }

    /// <summary>Seeds one artifact in a fresh context and runs to quiescence.</summary>
    public Task<RunResult> RunAsync<T>(T seed, Budget? budget = null,
        CancellationToken cancellationToken = default) where T : notnull
    {
        var context = new Context(_resources);
        context.Create(seed);
        return RunAsync(context, budget, cancellationToken);
    }

    /// <summary>Seeds one artifact and runs with a per-run progress sink.</summary>
    public Task<RunResult> RunAsync<T>(T seed, Budget? budget, IProgress<ProgressEvent>? progress,
        CancellationToken cancellationToken = default) where T : notnull
    {
        var context = new Context(_resources);
        context.Create(seed);
        return RunAsync(context, budget, progress, cancellationToken);
    }

    /// <summary>Runs over a prepared context.</summary>
    public Task<RunResult> RunAsync(Context context, Budget? budget = null,
        CancellationToken cancellationToken = default) =>
        RunAsync(context, budget, progress: null, cancellationToken);

    /// <summary>Runs over a prepared context with a per-run progress sink overriding the configured one.</summary>
    public async Task<RunResult> RunAsync(Context context, Budget? budget, IProgress<ProgressEvent>? progress,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        context.BeginRun();
        RuntimeResources? perRun = null;
        try
        {
            RuntimeResources effective;
            if (_config.ResourcesFactory is { } factory)
            {
                perRun = factory(_resourceContext)
                        ?? throw new InvalidOperationException("resources factory returned null");
                effective = perRun;
            }
            else
            {
                effective = context.Resources ?? _resources;
            }
            if (_overrides.Count > 0)
            {
                effective = effective.WithOverrides(_overrides.ToDictionary(pair => pair.Key, pair => pair.Value));
            }
            try
            {
                SeedExpectationManifest(context);
                var runtime = new Runtime(_pipeline, _config, effective, _resourceContext);
                var stats = await runtime.RunAsync(context, budget, cancellationToken: cancellationToken, progress: progress)
                    .ConfigureAwait(false);
                return new RunResult(context, stats);
            }
            finally
            {
                if (perRun is not null)
                {
                    await perRun.DisposeAsync().ConfigureAwait(false);
                }
            }
        }
        finally
        {
            context.EndRun();
        }
    }

    private void SeedExpectationManifest(Context context)
    {
        var manifest = _pipeline.ExpectationManifest;
        if (manifest.Expectations.Count == 0)
        {
            return;
        }
        var id = $"expectation-manifest:{manifest.ManifestSha256}";
        if (context.Get(id) is null)
        {
            context.Create(manifest, id);
        }
    }

    /// <summary>
    /// Drains committed <see cref="PendingAction"/> artifacts without running flow
    /// nodes (for startup/manual recovery or an application-owned timer/worker).
    /// Returns the number of pending actions processed; the same at-least-once
    /// and <see cref="IOutboxDispatcher"/> idempotency contract applies.
    /// </summary>
    public async Task<int> FlushPendingActionsAsync(
        Context context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (_config.Dispatcher is null)
        {
            return 0;
        }
        context.BeginRun();
        RuntimeResources? perRun = null;
        try
        {
            RuntimeResources effective;
            if (_config.ResourcesFactory is { } factory)
            {
                perRun = factory(_resourceContext)
                        ?? throw new InvalidOperationException("resources factory returned null");
                effective = perRun;
            }
            else
            {
                effective = context.Resources ?? _resources;
            }
            if (_overrides.Count > 0)
            {
                effective = effective.WithOverrides(_overrides.ToDictionary(pair => pair.Key, pair => pair.Value));
            }
            using var runScope = effective.BeginRun(_config.Budget, new UsageTracker());
            return await OutboxDrainer.DrainAsync(
                context,
                _config.Dispatcher,
                _config.OutboxRetry,
                _config.OnDispatchError,
                effective,
                cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            try
            {
                if (perRun is not null)
                {
                    await perRun.DisposeAsync().ConfigureAwait(false);
                }
            }
            finally
            {
                context.EndRun();
            }
        }
    }

    /// <summary>Synchronously drains pending outbox actions; prefer <see cref="FlushPendingActionsAsync"/>.</summary>
    public int FlushPendingActions(Context context) =>
        FlushPendingActionsAsync(context).GetAwaiter().GetResult();

    /// <summary>Synchronously seeds one artifact and runs to quiescence.</summary>
    public RunResult Run<T>(T seed) where T : notnull => RunAsync(seed).GetAwaiter().GetResult();

    /// <summary>Synchronously runs over a prepared context.</summary>
    public RunResult Run(Context context) => RunAsync(context).GetAwaiter().GetResult();
}
