namespace Reactifact.AI;

/// <summary>Assistant message returned by an <see cref="ILLMProvider"/>.</summary>
public sealed record LLMResponse
{
    /// <summary>The assistant message (text and/or tool calls).</summary>
    public LLMMessage Message { get; init; } = LLMMessage.Assistant("");

    /// <summary>Token usage, when reported by the provider.</summary>
    public LLMUsage? Usage { get; init; }

    /// <summary>Provider finish reason, for example <c>stop</c> or <c>tool_calls</c>.</summary>
    public string? FinishReason { get; init; }

    /// <summary>Model id reported by the provider.</summary>
    public string? Model { get; init; }

    /// <summary>Provider reasoning/thinking text, kept separate from the answer.</summary>
    public string? Reasoning { get; init; }

    /// <summary>Tool calls requested by the assistant message.</summary>
    public IReadOnlyList<LLMToolCall> ToolCalls => Message.ToolCalls ?? [];

    /// <summary>Creates a plain assistant text response.</summary>
    public static LLMResponse Text(string content, string? model = null, LLMUsage? usage = null) => new()
    {
        Message = LLMMessage.Assistant(content),
        Model = model,
        Usage = usage,
        FinishReason = "stop",
    };

    /// <summary>Creates an assistant response carrying tool calls.</summary>
    public static LLMResponse WithToolCalls(
        IEnumerable<LLMToolCall> calls,
        string? content = null,
        string? model = null,
        LLMUsage? usage = null) => new()
        {
            Message = LLMMessage.Assistant(content, calls.ToArray()),
            Model = model,
            Usage = usage,
            FinishReason = "tool_calls",
        };
}
