using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Reactifact.AspNetCore;

/// <summary>One-call mapping for Reactifact API endpoints plus the optional HTML dashboard.</summary>
public static class ReactifactDashboardEndpointExtensions
{
    /// <summary>
    /// Maps the Reactifact API (<c>/run</c>, <c>/stream</c>) and, by default, the
    /// dashboard pages under the same route prefix: <c>/traces</c>,
    /// <c>/sessions</c>, <c>/hitl</c>, <c>/contracts</c> and their JSON/UI APIs.
    /// Use <see cref="ReactifactDashboardOptions.MapTracePages"/>,
    /// <see cref="ReactifactDashboardOptions.MapContractsPage"/> or the
    /// <c>MapReactifactTracePages</c>/<c>MapReactifactContractsPage</c> extensions
    /// to map only selected surfaces.
    /// </summary>
    public static RouteGroupBuilder MapReactifactDashboard(
        this IEndpointRouteBuilder endpoints,
        Application application,
        Action<ReactifactDashboardOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentNullException.ThrowIfNull(application);
        var options = new ReactifactDashboardOptions();
        configure?.Invoke(options);
        var mapped = ReactifactEndpointRouteBuilderExtensions.MapReactifactCore(endpoints, application, options);
        if (options.MapContractsPage)
        {
            ReactifactPagesEndpointExtensions.MapContractsPages(
                mapped.Group, mapped.Effective, mapped.Prefix, options.ContractsTitle, options.TemplateDirectory);
        }
        if (options.MapTracePages)
        {
            ReactifactPagesEndpointExtensions.MapTracePages(
                mapped.Group, mapped.Store, mapped.Prefix, options.Title, options.TemplateDirectory,
                options.TraceColumns, options.OwnerResolver, options.AllowUnownedTraces, options.DashboardId);
            mapped.Group.MapGet("/ui", () => Results.Redirect(mapped.Prefix + "/traces"));
        }
        EndpointSecurity.Apply(endpoints, mapped.Group, options.RequireAuthorization);
        return mapped.Group;
    }
}
