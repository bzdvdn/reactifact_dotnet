using System.Text.Json;
using Reactifact.AI;
namespace Reactifact.A2A;
/// <summary>LLM tool delegating to a remote A2A agent via <c>message/send</c>.</summary>
public sealed class A2AAgentTool
{
    private readonly A2AClient _client;
    /// <summary>Creates a tool for a remote A2A agent.</summary>
    public A2AAgentTool(string? url = null, A2AClient? client = null, string name = "a2a_agent", string? description = null,
        string? cardUrl = null, IReadOnlyDictionary<string, string>? headers = null)
    {
        if ((url is null) == (client is null))
        {
            throw new ArgumentException("A2AAgentTool requires exactly one of url or client");
        }
        _client = client ?? new A2AClient(url!, cardUrl, headers);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Name = name;
        Description = description ?? $"Send a request to the A2A agent at {_client.Url} and get its reply.";
    }
    /// <summary>Tool name.</summary>
    public string Name { get; }
    /// <summary>Tool description.</summary>
    public string Description { get; }
    /// <summary>Underlying client.</summary>
    public A2AClient Client => _client;
    /// <summary>Sends a message and returns its reply text.</summary>
    public async ValueTask<string> ExecuteAsync(string message, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        var result = await _client.SendAsync(message, cancellationToken: cancellationToken).ConfigureAwait(false);
        return A2AHelpers.ReplyText(result);
    }
    /// <summary>Wraps the tool as an <see cref="LLMTool"/> for <c>ToolLoop</c>.</summary>
    public LLMTool ToLLMTool() => new()
    {
        Name = Name,
        Description = Description,
        ParametersSchema = """{"type":"object","properties":{"message":{"type":"string","description":"The request to send to the remote agent."}},"required":["message"],"additionalProperties":false}""",
        Handler = async (argumentsJson, _, cancellationToken) =>
        {
            using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(argumentsJson) ? "{}" : argumentsJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Object ||
                !doc.RootElement.TryGetProperty("message", out var messageElement) ||
                messageElement.ValueKind != JsonValueKind.String ||
                string.IsNullOrWhiteSpace(messageElement.GetString()))
            {
                throw new InvalidOperationException("'message' is required");
            }
            return await ExecuteAsync(messageElement.GetString()!, cancellationToken).ConfigureAwait(false);
        },
    };
}
