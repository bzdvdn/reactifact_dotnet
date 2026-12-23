using Microsoft.Extensions.AI;

namespace Reactifact.AI;

/// <summary>One discovered agent tool: its <see cref="AIFunction"/> plus catalog metadata.</summary>
public sealed class AgentTool
{
    internal AgentTool(AIFunction function, ToolAttribute attribute)
    {
        Function = function;
        Name = function.Name;
        Description = function.Description ?? "";
        Group = attribute.Group;
        Tags = attribute.Tags ?? [];
        Destructive = attribute.Destructive;
        RequiresApproval = attribute.RequiresApproval;
    }

    /// <summary>Tool name shown to the model.</summary>
    public string Name { get; }

    /// <summary>Tool description shown to the model.</summary>
    public string Description { get; }

    /// <summary>Function usable in <see cref="ChatOptions.Tools"/>.</summary>
    public AIFunction Function { get; }

    /// <summary>Optional catalog group.</summary>
    public string? Group { get; }

    /// <summary>Catalog tags.</summary>
    public IReadOnlyList<string> Tags { get; }

    /// <summary>True when the tool mutates external state.</summary>
    public bool Destructive { get; }

    /// <summary>True when a human must approve a call before execution.</summary>
    public bool RequiresApproval { get; }
}
