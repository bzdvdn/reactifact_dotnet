namespace Reactifact.Mcp;

/// <summary>
/// Ambient per-call MCP caller context bound for the duration of a
/// <c>tools/call</c> handler. Tools use it for request identity and the
/// caller's raw bearer token (Python <c>current_mcp_token()</c> parity)
/// without threading transport metadata through every tool signature.
/// </summary>
public static class McpRequestContext
{
    private static readonly AsyncLocal<McpRequestInfo?> CurrentInfo = new();

    /// <summary>Current request metadata, or an empty record outside a tool call.</summary>
    public static McpRequestInfo Current => CurrentInfo.Value ?? new McpRequestInfo();

    /// <summary>Raw caller bearer token, or an empty string when anonymous.</summary>
    public static string Token => Current.Token;

    /// <summary>Verified caller user id, or an empty string when anonymous.</summary>
    public static string UserId => Current.UserId;

    /// <summary>Caller claims (verified JWT payload, when available).</summary>
    public static IReadOnlyDictionary<string, object?> Claims => Current.Claims;

    /// <summary>HTTP request headers captured by the transport, when available.</summary>
    public static IReadOnlyDictionary<string, string> Headers => Current.Headers;

    /// <summary>Binds request metadata for the current async flow; dispose to restore the previous scope.</summary>
    public static IDisposable Bind(McpRequestInfo info)
    {
        ArgumentNullException.ThrowIfNull(info);
        var previous = CurrentInfo.Value;
        CurrentInfo.Value = info;
        return new Scope(previous);
    }

    /// <summary>Binds a caller token and optional claims for tests or non-HTTP transports.</summary>
    public static IDisposable Bind(
        string token = "",
        IReadOnlyDictionary<string, object?>? claims = null,
        string userId = "",
        IReadOnlyDictionary<string, string>? headers = null) =>
        Bind(new McpRequestInfo
        {
            Token = token ?? "",
            UserId = userId ?? "",
            Claims = claims ?? new Dictionary<string, object?>(StringComparer.Ordinal),
            Headers = headers ?? new Dictionary<string, string>(StringComparer.Ordinal),
        });

    private sealed class Scope(McpRequestInfo? previous) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            CurrentInfo.Value = previous;
        }
    }
}
