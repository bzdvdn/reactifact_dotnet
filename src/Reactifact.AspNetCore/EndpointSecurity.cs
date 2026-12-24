using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;

namespace Reactifact.AspNetCore;

/// <summary>
/// Secure-by-default authorization convention: when ASP.NET Core
/// authorization services are registered, mapped Reactifact endpoints require
/// an authenticated/authorized user unless the caller explicitly opts out.
/// </summary>
internal static class EndpointSecurity
{
    public static void Apply(IEndpointRouteBuilder endpoints, RouteGroupBuilder group,
        bool? explicitRequirement)
    {
        if (ShouldRequire(endpoints, explicitRequirement))
        {
            group.RequireAuthorization();
        }
    }

    public static void ApplyAuto(IEndpointRouteBuilder endpoints, IEndpointRouteBuilder group)
    {
        if (ShouldRequire(endpoints, explicitRequirement: null) && group is IEndpointConventionBuilder builder)
        {
            builder.RequireAuthorization();
        }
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
}
