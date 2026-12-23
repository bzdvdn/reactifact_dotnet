using Microsoft.Extensions.AI;

namespace Reactifact.AI;

/// <summary>
/// Searchable catalog of <see cref="AgentTool"/> instances with optional
/// approval enforcement for destructive/approval-required tools and direct
/// invocation by name.
/// </summary>
public sealed class ToolCatalog
{
    private readonly Dictionary<string, AgentTool> _byName;

    /// <summary>Creates a catalog over discovered tools.</summary>
    /// <param name="tools">Tools to index; names must be unique.</param>
    /// <param name="approval">Optional approval policy for tools requiring approval.</param>
    public ToolCatalog(IEnumerable<AgentTool> tools, IToolApprovalPolicy? approval = null)
    {
        ArgumentNullException.ThrowIfNull(tools);
        Approval = approval;
        var list = tools.ToArray();
        _byName = new Dictionary<string, AgentTool>(StringComparer.Ordinal);
        foreach (var tool in list)
        {
            if (!_byName.TryAdd(tool.Name, tool))
            {
                throw new ArgumentException($"duplicate tool name '{tool.Name}'", nameof(tools));
            }
        }
        Tools = list;
    }

    /// <summary>Discovers <see cref="ToolAttribute"/> methods and indexes them as a catalog.</summary>
    public static ToolCatalog FromObject(
        object target,
        RuntimeResources? resources = null,
        IToolApprovalPolicy? approval = null) =>
        new(AgentTools.FromObject(target, resources), approval);

    /// <summary>All tools in discovery order.</summary>
    public IReadOnlyList<AgentTool> Tools { get; }

    /// <summary>Optional approval policy.</summary>
    public IToolApprovalPolicy? Approval { get; }

    /// <summary>Distinct non-null groups in ordinal order.</summary>
    public IReadOnlyList<string> Groups => Tools
        .Select(tool => tool.Group)
        .Where(group => !string.IsNullOrWhiteSpace(group))
        .Select(group => group!)
        .Distinct(StringComparer.Ordinal)
        .OrderBy(group => group, StringComparer.Ordinal)
        .ToArray();

    /// <summary>Finds a tool by name, or null when unknown.</summary>
    public AgentTool? Find(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return _byName.TryGetValue(name, out var tool) ? tool : null;
    }

    /// <summary>
    /// Filters tools by a case-insensitive query over name, description, group
    /// and tags, with optional group/tag equality filters.
    /// </summary>
    public IReadOnlyList<AgentTool> Search(
        string? query = null,
        string? group = null,
        string? tag = null,
        bool includeDestructive = true)
    {
        IEnumerable<AgentTool> results = Tools;
        if (!includeDestructive)
        {
            results = results.Where(tool => !tool.Destructive);
        }
        if (!string.IsNullOrWhiteSpace(group))
        {
            results = results.Where(tool => string.Equals(tool.Group, group, StringComparison.Ordinal));
        }
        if (!string.IsNullOrWhiteSpace(tag))
        {
            results = results.Where(tool => tool.Tags.Contains(tag!, StringComparer.OrdinalIgnoreCase));
        }
        if (!string.IsNullOrWhiteSpace(query))
        {
            results = results.Where(tool =>
                Contains(tool.Name, query!) ||
                Contains(tool.Description, query!) ||
                Contains(tool.Group, query!) ||
                tool.Tags.Any(item => Contains(item, query!)));
        }
        return results.ToArray();
    }

    /// <summary>Returns the selected tools (or all tools) as <see cref="AITool"/> items for <see cref="ChatOptions.Tools"/>.</summary>
    public IReadOnlyList<AITool> ToAITools(IEnumerable<string>? names = null)
    {
        if (names is null)
        {
            return Tools.Select(tool => (AITool)tool.Function).ToArray();
        }
        var selected = new List<AITool>();
        foreach (var name in names)
        {
            if (Find(name) is not { } tool)
            {
                throw new KeyNotFoundException($"tool '{name}' not found");
            }
            selected.Add(tool.Function);
        }
        return selected;
    }

    /// <summary>
    /// Invokes a tool by name. Tools with <see cref="AgentTool.RequiresApproval"/>
    /// or <see cref="AgentTool.Destructive"/> set are passed through
    /// <see cref="Approval"/> first when a policy is configured.
    /// </summary>
    /// <exception cref="KeyNotFoundException">The tool name is unknown.</exception>
    /// <exception cref="ToolApprovalDeniedException">The approval policy rejected the call.</exception>
    public async Task<object?> InvokeAsync(
        string name,
        IReadOnlyDictionary<string, object?>? arguments = null,
        CancellationToken cancellationToken = default)
    {
        var tool = Find(name) ?? throw new KeyNotFoundException($"tool '{name}' not found");
        var values = arguments ?? new Dictionary<string, object?>();
        if ((tool.RequiresApproval || tool.Destructive) && Approval is { } approval)
        {
            var approved = await approval.ApproveAsync(tool, values, cancellationToken).ConfigureAwait(false);
            if (!approved)
            {
                throw new ToolApprovalDeniedException(tool.Name);
            }
        }
        var functionArguments = arguments is null ? null : new AIFunctionArguments(new Dictionary<string, object?>(arguments));
        return await tool.InvokeAsync(functionArguments, cancellationToken).ConfigureAwait(false);
    }

    private static bool Contains(string? text, string query) =>
        text is not null && text.Contains(query, StringComparison.OrdinalIgnoreCase);
}
