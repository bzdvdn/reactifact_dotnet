using Microsoft.AspNetCore.Http;
using Reactifact.Mcp;

namespace Reactifact.Mcp.AspNetCore;

/// <summary>Options for <c>MapMcp</c> HTTP endpoint mapping.</summary>
public sealed class McpHttpEndpointOptions
{
    /// <summary>Route path for JSON-RPC POST requests (default <c>/mcp</c>).</summary>
    public string Path { get; set; } = "/mcp";

    /// <summary>
    /// Require an authorized user on the MCP endpoint. Null auto-detects
    /// registered ASP.NET Core authorization services; false allows anonymous
    /// access (the default app security warning is logged when unset and no
    /// authorization services are registered).
    /// </summary>
    public bool? RequireAuthorization { get; set; }

    /// <summary>Maximum accepted request body size in bytes; 0 disables the check (default 1 MiB).</summary>
    public long MaxRequestBodyBytes { get; set; } = 1024 * 1024;

    /// <summary>
    /// Optional hook to enrich or replace the transport metadata attached to
    /// each MCP request (for example custom session ids).
    /// </summary>
    public Func<HttpContext, McpRequestInfo, McpRequestInfo>? RequestInfoFactory { get; set; }
}
