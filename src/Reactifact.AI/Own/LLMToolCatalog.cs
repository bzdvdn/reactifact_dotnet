using System.Diagnostics;
using System.Text.Json;

namespace Reactifact.AI;

/// <summary>
/// Searchable catalog of framework-owned <see cref="LLMTool"/> instances with
/// optional approval gate enforcement and direct raw-JSON invocation.
/// </summary>
public sealed class LLMToolCatalog
{
    private readonly Dictionary<string, LLMTool> _byName;

    /// <summary>Creates a catalog over tools; names must be unique.</summary>
    /// <param name="tools">Tools to index.</param>
    /// <param name="approval">Optional approval gate for approval-required/destructive tools.</param>
    public LLMToolCatalog(IEnumerable<LLMTool> tools, IToolApprovalGate? approval = null)
    {
        ArgumentNullException.ThrowIfNull(tools);
        Approval = approval;
        var list = tools.ToArray();
        _byName = new Dictionary<string, LLMTool>(StringComparer.Ordinal);
        foreach (var tool in list)
        {
            if (!_byName.TryAdd(tool.Name, tool))
            {
                throw new ArgumentException($"duplicate tool name '{tool.Name}'", nameof(tools));
            }
        }
        Tools = list;
    }

    /// <summary>Discovers <see cref="ToolAttribute"/> methods on a target object as a catalog.</summary>
    public static LLMToolCatalog FromObject(
        object target,
        RuntimeResources? resources = null,
        IToolApprovalGate? approval = null) =>
        new(LLMTools.FromObject(target, resources), approval);

    /// <summary>All tools in discovery order.</summary>
    public IReadOnlyList<LLMTool> Tools { get; }

    /// <summary>Optional approval gate.</summary>
    public IToolApprovalGate? Approval { get; }

    /// <summary>Distinct non-null groups in ordinal order.</summary>
    public IReadOnlyList<string> Groups => Tools
        .Select(tool => tool.Group)
        .Where(group => !string.IsNullOrWhiteSpace(group))
        .Select(group => group!)
        .Distinct(StringComparer.Ordinal)
        .OrderBy(group => group, StringComparer.Ordinal)
        .ToArray();

    /// <summary>Finds a tool by name, or null when unknown.</summary>
    public LLMTool? Find(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return _byName.TryGetValue(name, out var tool) ? tool : null;
    }

    /// <summary>Filters tools by case-insensitive query over name, description, group and tags.</summary>
    public IReadOnlyList<LLMTool> Search(
        string? query = null,
        string? group = null,
        string? tag = null,
        bool includeDestructive = true)
    {
        IEnumerable<LLMTool> results = Tools;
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

    /// <summary>Returns selected tools (or all tools) for an <see cref="LLMRequest"/>.</summary>
    public IReadOnlyList<LLMTool> Select(IEnumerable<string>? names = null)
    {
        if (names is null)
        {
            return Tools;
        }
        var selected = new List<LLMTool>();
        foreach (var name in names)
        {
            if (Find(name) is not { } tool)
            {
                throw new KeyNotFoundException($"tool '{name}' not found");
            }
            selected.Add(tool);
        }
        return selected;
    }

    /// <summary>
    /// Invokes a tool by name with raw JSON arguments. Approval-required and
    /// destructive tools consult <see cref="Approval"/> when configured; a
    /// denied or pending outcome throws <see cref="ToolApprovalDeniedException"/>.
    /// </summary>
    public async Task<object?> InvokeAsync(
        string name,
        string argumentsJson = "{}",
        RuntimeResources? resources = null,
        CancellationToken cancellationToken = default)
    {
        var tool = Find(name) ?? throw new KeyNotFoundException($"tool '{name}' not found");
        if ((tool.RequiresApproval || tool.Destructive) && Approval is { } approval)
        {
            var call = new LLMToolCall("catalog-call", tool.Name, argumentsJson);
            var outcome = await approval.DecideAsync(tool, call, cancellationToken).ConfigureAwait(false);
            if (outcome != ToolApprovalOutcome.Approved)
            {
                throw new ToolApprovalDeniedException(tool.Name);
            }
        }
        using var activity = ReactifactTelemetry.Source.StartActivity("reactifact.tool");
        activity?.SetTag("reactifact.tool.name", tool.Name);
        if (tool.Group is not null)
        {
            activity?.SetTag("reactifact.tool.group", tool.Group);
        }
        activity?.SetTag("reactifact.tool.destructive", tool.Destructive);
        activity?.SetTag("reactifact.tool.requires_approval", tool.RequiresApproval);
        var watch = Stopwatch.StartNew();
        try
        {
            var result = await tool.Handler(
                argumentsJson,
                new ToolInvocationContext(resources ?? new RuntimeResources(), "catalog-call"),
                cancellationToken).ConfigureAwait(false);
            activity?.SetTag("reactifact.tool.succeeded", true);
            ReactifactTelemetry.RecordToolCall(
                tool.Name, tool.Group, tool.Destructive, tool.RequiresApproval, true, watch.Elapsed.TotalMilliseconds,
                arguments: argumentsJson,
                output: result as string ?? JsonSerializer.Serialize(result, JsonDefaults.Options));
            return result;
        }
        catch (Exception ex)
        {
            activity?.SetTag("reactifact.tool.succeeded", false);
            activity?.SetStatus(ActivityStatusCode.Error, ex.Message);
            ReactifactTelemetry.RecordToolCall(
                tool.Name, tool.Group, tool.Destructive, tool.RequiresApproval, false,
                watch.Elapsed.TotalMilliseconds, ex.Message,
                arguments: argumentsJson);
            throw;
        }
    }

    private static bool Contains(string? text, string query) =>
        text is not null && text.Contains(query, StringComparison.OrdinalIgnoreCase);
}
