namespace Reactifact.Mcp;

/// <summary>Thrown when an MCP server returns a JSON-RPC error or an invalid response.</summary>
/// <param name="message">Human-readable error message.</param>
/// <param name="code">JSON-RPC error code, when available.</param>
/// <param name="errorData">Optional raw JSON-RPC error data.</param>
public sealed class McpException(string message, int? code = null, string? errorData = null) : Exception(message)
{
    /// <summary>JSON-RPC error code, when available.</summary>
    public int? Code { get; } = code;

    /// <summary>Optional raw JSON-RPC error data.</summary>
    public string? ErrorData { get; } = errorData;
}
