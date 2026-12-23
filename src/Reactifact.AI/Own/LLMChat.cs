namespace Reactifact.AI;

/// <summary>High-level helpers for direct calls to own-layer providers.</summary>
public static class LLMChat
{
    /// <summary>Sends one user prompt (with optional tools/instructions) and returns assistant text.</summary>
    public static async Task<string> AskAsync(
        this ILLMProvider provider,
        string prompt,
        IReadOnlyList<LLMTool>? tools = null,
        string? instructions = null,
        string? model = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentException.ThrowIfNullOrWhiteSpace(prompt);
        var request = new LLMRequest
        {
            Messages = [LLMMessage.User(prompt)],
            Tools = tools ?? [],
            SystemPrompt = instructions,
            Model = model,
        };
        var response = await provider.CompleteAsync(request, cancellationToken).ConfigureAwait(false);
        return response.Message.Content ?? "";
    }
}
