using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Reactifact;
using Reactifact.Hosting;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>Registers Reactifact applications and resources in an <see cref="IServiceCollection"/>.</summary>
public static class ReactifactServiceCollectionExtensions
{
    /// <summary>Registers a Reactifact application from options.</summary>
    /// <param name="services">Application service collection.</param>
    /// <param name="configure">Configures <see cref="ReactifactOptions"/>.</param>
    /// <returns>The service collection for chaining.</returns>
    public static IServiceCollection AddReactifact(
        this IServiceCollection services,
        Action<ReactifactOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configure);
        services.AddOptions<ReactifactOptions>().Configure(configure);
        services.TryAddSingleton(ReactifactApplicationFactory.Create);
        services.TryAddSingleton(sp => sp.GetRequiredService<Application>().Resources);
        return services;
    }

    /// <summary>Registers a Reactifact application for a prebuilt flow.</summary>
    /// <param name="services">Application service collection.</param>
    /// <param name="flow">Flow to compile into the application.</param>
    /// <param name="configure">Optional additional options (run config, trace store, resources).</param>
    /// <returns>The service collection for chaining.</returns>
    public static IServiceCollection AddReactifact(
        this IServiceCollection services,
        Flow flow,
        Action<ReactifactOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(flow);
        return services.AddReactifact(options =>
        {
            options.Flow = flow;
            configure?.Invoke(options);
        });
    }
}

internal static class ReactifactApplicationFactory
{
    public static Application Create(IServiceProvider services)
    {
        var options = services.GetRequiredService<IOptions<ReactifactOptions>>().Value;
        if (options.Flow is not null && options.FlowFactory is not null)
        {
            throw new InvalidOperationException(
                "ReactifactOptions configures both Flow and FlowFactory; set exactly one.");
        }
        var flow = options.Flow ?? options.FlowFactory?.Invoke(services)
            ?? throw new InvalidOperationException(
                "ReactifactOptions is not configured: set ReactifactOptions.Flow or FlowFactory before resolving Application.");
        var config = options.RunConfig ?? new RunConfig();
        var resources = config.Resources ?? new RuntimeResources(services);
        resources.LoggerFactory ??= services.GetService<ILoggerFactory>();
        options.ConfigureResources?.Invoke(resources, services);
        var application = flow.BuildApplication(config);
        if (options.TraceStore is { } traceStore)
        {
            application = application.WithTraceStore(traceStore);
        }
        return ReferenceEquals(application.Resources, resources)
            ? application
            : application.WithResources(resources);
    }
}
