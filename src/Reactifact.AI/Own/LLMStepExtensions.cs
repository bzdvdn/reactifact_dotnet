namespace Reactifact.AI;

/// <summary>Flow recipe helpers for LLM-backed typed steps.</summary>
public static class LLMStepExtensions
{
    /// <summary>
    /// Mounts a typed node that renders a prompt from the source payload, calls
    /// an <see cref="ILLMProvider"/> resolved from <see cref="RuntimeResources"/>
    /// and deserializes the JSON reply into <typeparamref name="TOut"/>.
    /// </summary>
    /// <param name="flow">Flow receiving the node.</param>
    /// <param name="name">Unique node name.</param>
    /// <param name="source">Source input port.</param>
    /// <param name="prompt">Maps the source payload to user prompt text; defaults to options template or ToString.</param>
    /// <param name="options">Optional model/prompt/retry configuration.</param>
    public static NodeHandle<TOut> AddLLMStep<TInput, TOut>(
        this Flow flow,
        string name,
        Port<TInput> source,
        Func<TInput, string>? prompt = null,
        LLMStepOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(flow);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(source);
        var effective = options ?? new LLMStepOptions();
        var inputName = "input";
        return flow.Node<TOut>(
            name,
            async ctx =>
            {
                var input = ctx.Value<TInput>(inputName);
                var text = prompt is not null
                    ? prompt(input)
                    : effective.Prompt is not null
                        ? effective.Prompt.Render(input!)
                        : input?.ToString() ?? "";
                ctx.Progress($"Calling LLM for {name}…", ProgressKind.Agent,
                    new Dictionary<string, object?> { ["model"] = effective.Model ?? "default" });
                var provider = ctx.Resources.Require<ILLMProvider>();
                var request = new LLMRequest
                {
                    SystemPrompt = effective.SystemPrompt,
                    Messages = [LLMMessage.User(text)],
                    Model = effective.Model,
                    Temperature = effective.Temperature,
                    MaxOutputTokens = effective.MaxOutputTokens,
                };
                return await StructuredLLM.CompleteAsync<TOut>(
                    provider,
                    request,
                    effective.Instructions,
                    effective.MaxAttempts,
                    ctx.CancellationToken).ConfigureAwait(false);
            },
            Inputs.Of((inputName, source)),
            priority: effective.Priority);
    }
}
