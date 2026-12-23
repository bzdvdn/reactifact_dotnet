using Microsoft.Extensions.AI;

namespace Reactifact.AI;

/// <summary>High-level helpers for using <see cref="IChatClient"/> with tools.</summary>
public static class AgentChat
{
    /// <summary>
    /// Wraps a chat client with automatic tool invocation up to
    /// <paramref name="maxIterations"/> model/tool round trips per request.
    /// </summary>
    public static IChatClient WithTools(this IChatClient client, int maxIterations = 8)
    {
        ArgumentNullException.ThrowIfNull(client);
        if (maxIterations < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(maxIterations), "maxIterations must be at least 1");
        }
        return new FunctionInvokingChatClient(client)
        {
            MaximumIterationsPerRequest = maxIterations,
        };
    }

    /// <summary>Sends one user prompt with optional tools and instructions and returns the assistant text.</summary>
    public static async Task<string> AskAsync(
        IChatClient client,
        string prompt,
        IEnumerable<AITool>? tools = null,
        string? instructions = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentException.ThrowIfNullOrWhiteSpace(prompt);
        var options = new ChatOptions { Instructions = instructions };
        if (tools is not null)
        {
            options.Tools = [.. tools];
        }
        var response = await client
            .GetResponseAsync([new ChatMessage(ChatRole.User, prompt)], options, cancellationToken)
            .ConfigureAwait(false);
        return response.Text ?? "";
    }
}
