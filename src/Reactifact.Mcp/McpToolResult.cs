using System.Text.Json;

namespace Reactifact.Mcp;

/// <summary>Result of one MCP <c>tools/call</c> invocation.</summary>
/// <param name="Text">Concatenated text content blocks.</param>
/// <param name="IsError">True when the MCP server reported an error result.</param>
/// <param name="Data">Optional structured content returned by the server.</param>
public sealed record McpToolResult(string Text, bool IsError = false, JsonElement? Data = null);
