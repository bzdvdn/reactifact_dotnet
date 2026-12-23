namespace Reactifact;

/// <summary>A compiled flow plus its run configuration; the executable surface.</summary>
public sealed class Application
{
    private readonly CompiledFlow _pipeline;
    private readonly RunConfig _config;
    private readonly IServiceProvider? _services;

    internal Application(CompiledFlow pipeline, RunConfig? config, IServiceProvider? services = null)
    {
        _pipeline = pipeline;
        _config = config ?? new RunConfig();
        _services = services ?? _config.Services;
    }

    /// <summary>The compiled flow definition snapshot.</summary>
    public CompiledFlow Pipeline => _pipeline;

    /// <summary>The configuration this application was created with.</summary>
    public RunConfig Config => _config;

    /// <summary>The flow name.</summary>
    public string Name => _pipeline.Name;

    /// <summary>Returns a copy of this application that resolves services from the supplied provider.</summary>
    public Application WithServices(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        return new Application(_pipeline, _config, services);
    }

    /// <summary>
    /// Returns a copy of this application where <typeparamref name="T"/> resolves
    /// to <paramref name="instance"/> before falling back to the current services.
    /// </summary>
    public Application Override<T>(T instance) where T : class
    {
        ArgumentNullException.ThrowIfNull(instance);
        return new Application(_pipeline, _config, new OverrideServiceProvider(_services, typeof(T), instance));
    }

    /// <summary>Seeds one artifact in a fresh context and runs to quiescence.</summary>
    public Task<RunResult> RunAsync<T>(T seed, Budget? budget = null,
        CancellationToken cancellationToken = default) where T : notnull
    {
        var context = new Context();
        context.Create(seed);
        return RunAsync(context, budget, cancellationToken);
    }

    /// <summary>Runs over a prepared context.</summary>
    public async Task<RunResult> RunAsync(Context context, Budget? budget = null,
        CancellationToken cancellationToken = default)
    {
        var runtime = new Runtime(_pipeline, _config, _services);
        var stats = await runtime.RunAsync(context, budget, cancellationToken: cancellationToken)
            .ConfigureAwait(false);
        return new RunResult(context, stats);
    }

    /// <summary>Synchronously seeds one artifact and runs to quiescence.</summary>
    public RunResult Run<T>(T seed) where T : notnull => RunAsync(seed).GetAwaiter().GetResult();

    /// <summary>Synchronously runs over a prepared context.</summary>
    public RunResult Run(Context context) => RunAsync(context).GetAwaiter().GetResult();
}
