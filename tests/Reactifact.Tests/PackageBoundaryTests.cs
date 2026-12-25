using Reactifact.AspNetCore;

namespace Reactifact.Tests;

public class PackageBoundaryTests
{
    [Fact]
    public void AspNetCore_Does_Not_Reference_Or_Embed_The_Dashboard()
    {
        var assembly = typeof(ReactifactApiOptions).Assembly;
        var references = assembly.GetReferencedAssemblies().Select(name => name.Name).ToArray();

        Assert.DoesNotContain("Reactifact.AspNetCore.Dashboard", references);
        Assert.DoesNotContain(assembly.GetManifestResourceNames(),
            name => name.StartsWith("Reactifact.AspNetCore.templates.", StringComparison.Ordinal));
        Assert.Null(assembly.GetType("Reactifact.AspNetCore.ReactifactPagesEndpointExtensions", throwOnError: false));
        Assert.Null(assembly.GetType("Reactifact.AspNetCore.UiTraceService", throwOnError: false));
    }

    [Fact]
    public void Dashboard_References_AspNetCore_And_Embeds_Templates()
    {
        var assembly = typeof(ReactifactPagesEndpointExtensions).Assembly;
        var references = assembly.GetReferencedAssemblies().Select(name => name.Name).ToArray();

        Assert.Contains("Reactifact.AspNetCore", references);
        Assert.Contains(assembly.GetManifestResourceNames(),
            name => name == "Reactifact.AspNetCore.Dashboard.templates.traces.html");
    }
}
