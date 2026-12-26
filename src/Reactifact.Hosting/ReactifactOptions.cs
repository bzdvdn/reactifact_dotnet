namespace Reactifact.Hosting;

/// <summary>Configuration for registering a Reactifact <see cref="Application"/> in Microsoft.Extensions.DependencyInjection.</summary>
public sealed class ReactifactOptions
{
    /// <summary>Prebuilt flow to compile into the application. Mutually exclusive with <see cref="FlowFactory"/>.</summary>
    public Flow? Flow { get; set; }

    /// <summary>Factory that builds the flow from the application service provider. Mutually exclusive with <see cref="Flow"/>.</summary>
    public Func<IServiceProvider, Flow>? FlowFactory { get; set; }

    /// <summary>Optional run configuration (budget, tracing, services, resources, outbox dispatcher).</summary>
    public RunConfig? RunConfig { get; set; }

    /// <summary>Optional trace store applied with <see cref="Application.WithTraceStore"/> (enables tracing).</summary>
    public ITraceStore? TraceStore { get; set; }

    /// <summary>
    /// Optional callback to add typed resources or configuration to the effective
    /// <see cref="RuntimeResources"/>. The registry already falls back to the
    /// application <see cref="IServiceProvider"/> unless <see cref="RunConfig"/>
    /// supplied its own <see cref="RunConfig.Resources"/>.
    /// </summary>
    public Action<RuntimeResources, IServiceProvider>? ConfigureResources { get; set; }
}
