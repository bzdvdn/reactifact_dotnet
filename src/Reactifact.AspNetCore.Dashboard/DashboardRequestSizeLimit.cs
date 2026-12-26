using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;

namespace Reactifact.AspNetCore;

/// <summary>Dashboard-local request body limit enforcement (keeps the Dashboard package decoupled from AspNetCore internals).</summary>
internal static class DashboardRequestSizeLimit
{
    public static IResult? Enforce(HttpContext context, long maxBytes)
    {
        if (maxBytes <= 0)
        {
            return null;
        }
        var feature = context.Features.Get<IHttpMaxRequestBodySizeFeature>();
        if (feature is { IsReadOnly: false })
        {
            feature.MaxRequestBodySize = maxBytes;
        }
        if (context.Request.ContentLength is { } length && length > maxBytes)
        {
            return Results.Json(
                new Dictionary<string, object?> { ["error"] = "request body too large" },
                JsonDefaults.Options,
                statusCode: StatusCodes.Status413PayloadTooLarge);
        }
        return null;
    }
}
