using Microsoft.Extensions.DependencyInjection;
using Reactifact;
using Reactifact.Hosting;

namespace Reactifact.Tests;

internal sealed record HostingSeed(string Text);
internal sealed record HostingAnswer(string Text);
internal interface IHostingPrefix
{
    string Value { get; }
}
internal sealed class HostingPrefix(string value) : IHostingPrefix
{
    public string Value => value;
}
internal static class HostingSteps
{
    [Node]
    public static HostingAnswer Format(
        HostingSeed seed,
        [FromService] IHostingPrefix prefix,
        Progress progress)
    {
        progress.Report("Formatting hosting answer…", ProgressKind.Agent);
        return new HostingAnswer($"{prefix.Value}:{seed.Text}");
    }
}

public class HostingTests
{
    private static Flow BuildFlow()
    {
        var flow = new Flow("hosting");
        var seed = flow.Input<HostingSeed>();
        var answer = flow.Node<HostingAnswer>("format", HostingSteps.Format, Inputs.Of(("seed", seed)));
        flow.Output(answer);
        return flow;
    }

    [Fact]
    public async Task AddReactifact_Registers_Application_And_Injects_DI_Services()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IHostingPrefix>(new HostingPrefix("di"));
        services.AddReactifact(options =>
        {
            options.Flow = BuildFlow();
            options.RunConfig = new RunConfig { Budget = new Budget { MaxRuns = 10 } };
        });
        using var provider = services.BuildServiceProvider();

        var application = provider.GetRequiredService<Application>();
        var resources = provider.GetRequiredService<RuntimeResources>();

        Assert.Same(application, provider.GetRequiredService<Application>());
        Assert.Same(application.Resources, resources);
        var result = await application.RunAsync(new HostingSeed("ok"));
        Assert.Equal("di:ok", result.Require<HostingAnswer>().Data.Text);
    }

    [Fact]
    public async Task AddReactifact_Supports_FlowFactory_ConfigureResources_And_TraceStore()
    {
        var traceStore = new InMemoryTraceStore();
        var services = new ServiceCollection();
        services.AddSingleton<IHostingPrefix>(new HostingPrefix("factory"));
        services.AddReactifact(options =>
        {
            options.FlowFactory = _ => BuildFlow();
            options.RunConfig = new RunConfig { Budget = new Budget { MaxRuns = 10 } };
            options.TraceStore = traceStore;
            options.ConfigureResources = (resources, _) => resources.Set("marker", "configured");
        });
        using var provider = services.BuildServiceProvider();

        var application = provider.GetRequiredService<Application>();

        Assert.Equal("configured", application.Resources.Get("marker"));
        var result = await application.RunAsync(new HostingSeed("ok"));
        Assert.Equal("factory:ok", result.Require<HostingAnswer>().Data.Text);
        Assert.Single(traceStore.List());
    }

    [Fact]
    public void AddReactifact_Reports_Missing_Or_Conflicting_Flow_Configuration()
    {
        var missingServices = new ServiceCollection();
        missingServices.AddReactifact(_ => { });
        using var missingProvider = missingServices.BuildServiceProvider();
        var missing = Assert.Throws<InvalidOperationException>(() => missingProvider.GetRequiredService<Application>());
        Assert.Contains("Flow", missing.Message);

        var conflictingServices = new ServiceCollection();
        var flow = BuildFlow();
        conflictingServices.AddReactifact(options =>
        {
            options.Flow = flow;
            options.FlowFactory = _ => flow;
        });
        using var conflictingProvider = conflictingServices.BuildServiceProvider();
        var conflicting = Assert.Throws<InvalidOperationException>(
            () => conflictingProvider.GetRequiredService<Application>());
        Assert.Contains("FlowFactory", conflicting.Message);
    }
}
