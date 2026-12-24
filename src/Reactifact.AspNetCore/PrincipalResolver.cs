using System.Security.Claims;
using Microsoft.AspNetCore.Http;

namespace Reactifact.AspNetCore;

/// <summary>Resolves the session/trace owner id from the authenticated HTTP principal.</summary>
internal static class PrincipalResolver
{
    public static string? Resolve(HttpContext context, Func<HttpContext, string?>? custom = null)
    {
        if (custom is not null)
        {
            return Normalize(custom(context));
        }
        var user = context.User;
        if (user?.Identity?.IsAuthenticated != true)
        {
            return null;
        }
        return Normalize(user.FindFirstValue(ClaimTypes.NameIdentifier))
               ?? Normalize(user.FindFirstValue("sub"))
               ?? Normalize(user.FindFirstValue("oid"))
               ?? Normalize(user.Identity.Name);
    }

    private static string? Normalize(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
