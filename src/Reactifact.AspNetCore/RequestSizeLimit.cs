using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;

namespace Reactifact.AspNetCore;

internal static class RequestSizeLimit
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
