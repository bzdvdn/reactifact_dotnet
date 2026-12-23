using Microsoft.Extensions.AI;

namespace Reactifact.AI;

/// <summary>Helpers for declaring typed tools callable by a chat model.</summary>
public static class AgentTools
{
    /// <summary>Wraps a delegate as an <see cref="AIFunction"/> usable in <see cref="ChatOptions.Tools"/>.</summary>
    /// <param name="handler">Tool delegate whose parameters and return value define the tool schema.</param>
    /// <param name="name">Optional tool name; defaults to the delegate method name.</param>
    /// <param name="description">Optional tool description shown to the model.</param>
    public static AIFunction Function(Delegate handler, string? name = null, string? description = null)
    {
        ArgumentNullException.ThrowIfNull(handler);
        return AIFunctionFactory.Create(handler, name ?? handler.Method.Name, description ?? "", null);
    }
}
