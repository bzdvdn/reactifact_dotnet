using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Reactifact;
using Reactifact.Hosting;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>Registers the optional hosted outbox relay.</summary>
public static class ReactifactOutboxServiceCollectionExtensions
{
    /// <summary>Registers the hosted outbox worker using the supplied configuration.</summary>
    public static IServiceCollection AddReactifactOutboxWorker(
        this IServiceCollection services,
        Action<ReactifactOutboxWorkerOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configure);
        services.AddOptions<ReactifactOutboxWorkerOptions>().Configure(configure);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, ReactifactOutboxWorker>());
        return services;
    }

    /// <summary>Registers the hosted outbox worker for a session store.</summary>
    public static IServiceCollection AddReactifactOutboxWorker(
        this IServiceCollection services,
        ISessionStore store,
        Action<ReactifactOutboxWorkerOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        return services.AddReactifactOutboxWorker(options =>
        {
            options.Store = store;
            configure?.Invoke(options);
        });
    }
}
