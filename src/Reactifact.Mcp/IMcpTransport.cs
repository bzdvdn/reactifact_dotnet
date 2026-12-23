using System.Text.Json;

namespace Reactifact.Mcp;

/// <summary>JSON-RPC transport used by <see cref="McpClient"/>.</summary>
public interface IMcpTransport : IAsyncDisposable
{
    /// <summary>Sends a JSON-RPC request and returns its cloned <c>result</c> element.</summary>
    ValueTask<JsonElement> SendRequestAsync(
        string method,
        JsonElement? parameters,
        CancellationToken cancellationToken = default);

    /// <summary>Sends a JSON-RPC notification (no response expected).</summary>
    ValueTask SendNotificationAsync(
        string method,
        JsonElement? parameters,
        CancellationToken cancellationToken = default);
}
