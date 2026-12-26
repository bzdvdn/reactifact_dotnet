using System.Security.Cryptography;
using Microsoft.AspNetCore.Http;

namespace Reactifact.AspNetCore;

/// <summary>Defensive response headers and per-response CSP nonce for the HTML dashboard.</summary>
internal static class DashboardSecurityHeaders
{
    private const string NonceItemKey = "Reactifact.Dashboard.CspNonce";

    public static string EnsureNonce(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.Items.TryGetValue(NonceItemKey, out var existing) &&
            existing is string { Length: > 0 } nonce)
        {
            return nonce;
        }
        nonce = Convert.ToBase64String(RandomNumberGenerator.GetBytes(16));
        context.Items[NonceItemKey] = nonce;
        return nonce;
    }

    public static void Apply(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var nonce = EnsureNonce(context);
        var response = context.Response;
        response.Headers["X-Content-Type-Options"] = "nosniff";
        response.Headers["X-Frame-Options"] = "DENY";
        response.Headers["Referrer-Policy"] = "no-referrer";
        response.Headers["Cache-Control"] = "no-store";
        response.Headers["Content-Security-Policy"] =
            "default-src 'self'; " +
            $"script-src 'self' 'nonce-{nonce}'; " +
            $"style-src 'self' 'nonce-{nonce}'; " +
            "style-src-attr 'unsafe-inline'; " +
            "img-src 'self' data:; " +
            "font-src 'self' data:; " +
            "connect-src 'self'; " +
            "object-src 'none'; base-uri 'self'; frame-ancestors 'none'";
    }
}
