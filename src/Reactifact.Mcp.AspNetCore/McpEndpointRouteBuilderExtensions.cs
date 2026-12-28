using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Reactifact.Mcp;

namespace Reactifact.Mcp.AspNetCore;

/// <summary>ASP.NET Core minimal API mapping for a Reactifact <see cref="McpServer"/>.</summary>
public static class McpEndpointRouteBuilderExtensions
{
    /// <summary>
    /// Maps one JSON-RPC-over-HTTP POST endpoint (default <c>/mcp</c>) backed by
    /// <paramref name="server"/>. Requests are stateless: notifications return
    /// <c>202 Accepted</c> and request/response calls return application/json.
    /// </summary>
    public static RouteGroupBuilder MapMcp(
        this IEndpointRouteBuilder endpoints,
        McpServer server,
        Action<McpHttpEndpointOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentNullException.ThrowIfNull(server);
        var options = new McpHttpEndpointOptions();
        configure?.Invoke(options);
        var prefix = NormalizePath(options.Path);
        if (options.MaxRequestBodyBytes < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(configure), "MaxRequestBodyBytes cannot be negative");
        }
        var group = endpoints.MapGroup(prefix);
        if (ShouldRequireAuthorization(endpoints, options.RequireAuthorization))
        {
            group.RequireAuthorization();
        }
        group.MapPost("/", (Delegate)((HttpContext context) => HandleAsync(context, server, options)));
        // Streamable HTTP lifecycle: a stateless server does not offer a
        // standalone GET SSE stream, while DELETE is accepted idempotently for
        // clients that close their session.
        group.MapGet("/", () => Results.StatusCode(StatusCodes.Status405MethodNotAllowed));
        group.MapDelete("/", () => Results.NoContent());
        return group;
    }

    private static async Task<IResult> HandleAsync(
        HttpContext context,
        McpServer server,
        McpHttpEndpointOptions options)
    {
        if (options.MaxRequestBodyBytes > 0)
        {
            if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } feature)
            {
                feature.MaxRequestBodySize = options.MaxRequestBodyBytes;
            }
            if (context.Request.ContentLength is { } length && length > options.MaxRequestBodyBytes)
            {
                return Results.Json(
                    JsonRpcError(-32600, "request body too large"),
                    JsonDefaults.Options,
                    statusCode: StatusCodes.Status413PayloadTooLarge);
            }
        }
        string body;
        try
        {
            using var reader = new StreamReader(context.Request.Body, Encoding.UTF8);
            body = await reader.ReadToEndAsync(context.RequestAborted).ConfigureAwait(false);
        }
        catch (BadHttpRequestException ex)
        {
            return Results.Json(
                JsonRpcError(-32600, ex.Message),
                JsonDefaults.Options,
                statusCode: ex.StatusCode);
        }
        if (string.IsNullOrWhiteSpace(body))
        {
            return Results.Json(
                JsonRpcError(-32600, "invalid JSON-RPC request"),
                JsonDefaults.Options,
                statusCode: StatusCodes.Status400BadRequest);
        }
        var info = BuildRequestInfo(context, body);
        if (options.RequestInfoFactory is not null)
        {
            info = options.RequestInfoFactory(context, info);
        }
        var response = await server.HandleJsonAsync(body, info, context.RequestAborted).ConfigureAwait(false);
        if (response is null)
        {
            return Results.StatusCode(StatusCodes.Status202Accepted);
        }
        return Results.Text(response, "application/json; charset=utf-8");
    }

    private static McpRequestInfo BuildRequestInfo(HttpContext context, string body)
    {
        var info = new McpRequestInfo
        {
            Transport = "http",
            RequestId = "",
            SessionId = context.Request.Headers["Mcp-Session-Id"].FirstOrDefault() ?? "",
            ProtocolVersion = context.Request.Headers["MCP-Protocol-Version"].FirstOrDefault() ?? "",
        };
        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return info;
            }
            if (root.TryGetProperty("id", out var id) &&
                id.ValueKind is JsonValueKind.String or JsonValueKind.Number)
            {
                info = info with { RequestId = id.ValueKind == JsonValueKind.String ? id.GetString() ?? "" : id.GetRawText() };
            }
            if (root.TryGetProperty("params", out var parameters) && parameters.ValueKind == JsonValueKind.Object)
            {
                if (parameters.TryGetProperty("protocolVersion", out var version) &&
                    version.ValueKind == JsonValueKind.String &&
                    string.IsNullOrEmpty(info.ProtocolVersion))
                {
                    info = info with { ProtocolVersion = version.GetString() ?? "" };
                }
                if (parameters.TryGetProperty("clientInfo", out var clientInfo) &&
                    clientInfo.ValueKind == JsonValueKind.Object)
                {
                    var name = clientInfo.TryGetProperty("name", out var clientName) &&
                               clientName.ValueKind == JsonValueKind.String
                        ? clientName.GetString() ?? ""
                        : "";
                    var clientVersion = clientInfo.TryGetProperty("version", out var versionElement) &&
                                        versionElement.ValueKind == JsonValueKind.String
                        ? versionElement.GetString() ?? ""
                        : "";
                    info = info with { ClientName = name, ClientVersion = clientVersion };
                }
            }
        }
        catch (JsonException)
        {
            // The server returns the JSON-RPC parse error; transport metadata still applies.
        }
        return info;
    }

    private static Dictionary<string, object?> JsonRpcError(int code, string message) => new()
    {
        ["jsonrpc"] = "2.0",
        ["id"] = null,
        ["error"] = new Dictionary<string, object?>
        {
            ["code"] = code,
            ["message"] = message,
        },
    };

    private static bool ShouldRequireAuthorization(IEndpointRouteBuilder endpoints, bool? explicitRequirement)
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
        var required = endpoints.ServiceProvider.GetService(typeof(IAuthorizationService)) is not null;
        if (!required &&
            endpoints.ServiceProvider.GetService(typeof(ILoggerFactory)) is ILoggerFactory factory)
        {
            factory.CreateLogger("Reactifact.AspNetCore.Security").LogWarning(
                "Reactifact MCP endpoint is mapped anonymously because ASP.NET Core authorization services are not registered; " +
                "register AddAuthentication/AddAuthorization for production or explicitly set RequireAuthorization = false " +
                "to acknowledge anonymous access.");
        }
        return required;
    }

    private static string NormalizePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return "";
        }
        var value = path.Trim();
        if (!value.StartsWith('/'))
        {
            value = "/" + value;
        }
        return value == "/" ? "" : value.TrimEnd('/');
    }
}
