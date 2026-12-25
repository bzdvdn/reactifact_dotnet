using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging;

namespace Reactifact.AspNetCore;

/// <summary>
/// Secure-by-default authorization convention: when ASP.NET Core
/// authorization services are registered, mapped Reactifact endpoints require
/// an authenticated/authorized user unless the caller explicitly opts out.
/// When authorization services are absent and the caller left the requirement
/// unset, mapping emits a warning so anonymous exposure is never silent.
/// </summary>
internal static class EndpointSecurity
{
    public static void Apply(IEndpointRouteBuilder endpoints, RouteGroupBuilder group,
        bool? explicitRequirement)
    {
        if (ShouldRequire(endpoints, explicitRequirement))
        {
            group.RequireAuthorization();
            return;
        }
        WarnIfAnonymous(endpoints, explicitRequirement);
    }

    public static bool WillRequireAuthorization(IEndpointRouteBuilder endpoints, bool? explicitRequirement) =>
        ShouldRequire(endpoints, explicitRequirement);

    private static bool ShouldRequire(IEndpointRouteBuilder endpoints, bool? explicitRequirement)
    {
        if (explicitRequirement is { } requested)
        {
            if (requested && endpoints.ServiceProvider.GetService(typeof(IAuthorizationService)) is null)
            {
                throw new InvalidOperationException(
                    "RequireAuthorization was requested but ASP.NET Core authorization services are not registered; " +
                    "call builder.Services.AddAuthorization() and configure authentication first.");
            }
            return requested;
        }
        return endpoints.ServiceProvider.GetService(typeof(IAuthorizationService)) is not null;
    }

    private static void WarnIfAnonymous(IEndpointRouteBuilder endpoints, bool? explicitRequirement)
    {
        if (explicitRequirement is not null)
        {
            return;
        }
        if (endpoints.ServiceProvider.GetService(typeof(ILoggerFactory)) is not ILoggerFactory factory)
        {
            return;
        }
        factory.CreateLogger("Reactifact.AspNetCore.Security").LogWarning(
            "Reactifact endpoints are mapped anonymously because ASP.NET Core authorization services are not registered; " +
            "register AddAuthentication/AddAuthorization for production or explicitly set RequireAuthorization = false " +
            "to acknowledge anonymous access.");
    }
}
