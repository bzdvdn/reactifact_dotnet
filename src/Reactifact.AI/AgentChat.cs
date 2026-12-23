using Microsoft.Extensions.AI;

namespace Reactifact.AI;

/// <summary>High-level helpers for using <see cref="IChatClient"/> with tools.</summary>
public static class AgentChat
{
    /// <summary>
    /// Wraps a chat client so every call is recorded in the active
    /// <see cref="RunTrace"/> (model, tokens, duration, errors) and emits a
    /// <c>reactifact.llm</c> activity. Returns the client unchanged when it is
    /// already a <see cref="TracingChatClient"/>.
    /// </summary>
    public static IChatClient WithTracing(this IChatClient client)
    {
        ArgumentNullException.ThrowIfNull(client);
        return client is TracingChatClient ? client : new TracingChatClient(client);
    }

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

    /// <summary>
    /// Wraps a chat client with automatic tool invocation and an approval gate:
    /// before a tool marked <see cref="AgentTool.RequiresApproval"/> or
    /// <see cref="AgentTool.Destructive"/> runs, <paramref name="policy"/> is
    /// consulted; rejection throws <see cref="ToolApprovalDeniedException"/>.
    /// </summary>
    public static IChatClient WithTools(
        this IChatClient client,
        IToolApprovalPolicy policy,
        IEnumerable<AgentTool> tools,
        int maxIterations = 8)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentNullException.ThrowIfNull(tools);
        if (maxIterations < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(maxIterations), "maxIterations must be at least 1");
        }
        var byName = new Dictionary<string, AgentTool>(StringComparer.Ordinal);
        foreach (var tool in tools)
        {
            byName[tool.Function.Name] = tool;
        }
        var invoking = new FunctionInvokingChatClient(client)
        {
            MaximumIterationsPerRequest = maxIterations,
        };
        invoking.FunctionInvoker = async (context, cancellationToken) =>
        {
            var arguments = context.Arguments?.ToDictionary(pair => pair.Key, pair => pair.Value)
                            ?? new Dictionary<string, object?>();
            var result = byName.TryGetValue(context.Function.Name, out var tool)
                ? await InvokeAsync(tool, policy, context.Arguments, arguments, cancellationToken).ConfigureAwait(false)
                : await context.Function.InvokeAsync(context.Arguments, cancellationToken).ConfigureAwait(false);
            return result;
        };
        return invoking;
    }

    private static async ValueTask<object?> InvokeAsync(
        AgentTool tool,
        IToolApprovalPolicy policy,
        AIFunctionArguments? arguments,
        IReadOnlyDictionary<string, object?> values,
        CancellationToken cancellationToken)
    {
        if (tool.RequiresApproval || tool.Destructive)
        {
            var approved = await policy.ApproveAsync(tool, values, cancellationToken).ConfigureAwait(false);
            if (!approved)
            {
                throw new ToolApprovalDeniedException(tool.Name);
            }
        }
        return await tool.InvokeAsync(arguments, cancellationToken).ConfigureAwait(false);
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
