using Microsoft.AspNetCore.Builder;

namespace Reactifact.KnowledgeExample;

internal static class KnowledgeServerEndpointExtensions
{
    public static IEndpointConventionBuilder MapRouteGet(
        this WebApplication app, string pattern, Delegate handler) =>
        app.MapGet(pattern, handler);

    public static IEndpointConventionBuilder MapRouteDelete(
        this WebApplication app, string pattern, Delegate handler) =>
        app.MapDelete(pattern, handler);
}
