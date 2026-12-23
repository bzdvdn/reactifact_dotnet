namespace Reactifact.AI;

/// <summary>A named group of tools whose schemas stay hidden until the model loads the group.</summary>
public sealed class DeferredToolGroup
{
    /// <summary>Stable group id used by the <c>load_tools</c> built-in.</summary>
    public required string GroupId { get; init; }

    /// <summary>Human-readable group name.</summary>
    public string DisplayName { get; init; } = "";

    /// <summary>Human-readable group description.</summary>
    public string Description { get; init; } = "";

    /// <summary>Tool names expected in this group (used for discovery/search metadata).</summary>
    public IReadOnlyList<string> ToolNames { get; init; } = [];

    /// <summary>Loader returning the group's tools when first requested.</summary>
    public required Func<CancellationToken, ValueTask<IReadOnlyList<LLMTool>>> Loader { get; init; }

    /// <summary>Optional short title for catalog search.</summary>
    public string Title { get; init; } = "";

    /// <summary>Optional search tags propagated to tools in this group.</summary>
    public IReadOnlyList<string> Tags { get; init; } = [];

    /// <summary>Optional search keywords propagated to tools in this group.</summary>
    public IReadOnlyList<string> Keywords { get; init; } = [];

    /// <summary>Optional guidance describing when to use this group.</summary>
    public string WhenToUse { get; init; } = "";
}
