using System.Diagnostics;
using System.Text.Json;

namespace Reactifact.AI;

/// <summary>
/// Searchable catalog of framework-owned <see cref="LLMTool"/> instances with
/// optional lazy <see cref="DeferredToolGroup"/>s, built-in
/// <c>search_tools</c>/<c>invoke_tool</c>/<c>load_tools</c> tools, approval
/// gate enforcement and direct raw-JSON invocation.
/// </summary>
public sealed class LLMToolCatalog
{
    private readonly Dictionary<string, LLMTool> _base;
    private readonly Dictionary<string, DeferredToolGroup> _groups;
    private readonly Dictionary<string, Dictionary<string, LLMTool>> _loaded = new(StringComparer.Ordinal);
    private readonly Dictionary<string, LLMTool> _activated = new(StringComparer.Ordinal);
    private readonly Dictionary<string, LLMTool> _resolved = new(StringComparer.Ordinal);
    private readonly Dictionary<string, LLMTool> _builtins = new(StringComparer.Ordinal);
    private readonly Func<string, IReadOnlyList<LLMTool>, IReadOnlyList<LLMTool>>? _ranker;
    private readonly Func<string, CancellationToken, ValueTask<LLMTool?>>? _resolver;

    /// <summary>Creates a catalog over tools; names must be unique.</summary>
    /// <param name="tools">Tools to index.</param>
    /// <param name="approval">Optional approval gate for approval-required/destructive tools.</param>
    public LLMToolCatalog(IEnumerable<LLMTool> tools, IToolApprovalGate? approval = null)
        : this(tools, null, approval, searchEnabled: false, invokeEnabled: false, ranker: null, resolver: null)
    {
    }

    /// <summary>Creates a catalog over tools with optional deferred groups and built-ins.</summary>
    /// <param name="tools">Base tools always visible to the model.</param>
    /// <param name="groups">Deferred tool groups whose schemas load on demand.</param>
    /// <param name="approval">Optional approval gate for approval-required/destructive tools.</param>
    /// <param name="searchEnabled">Expose the built-in <c>search_tools</c> tool.</param>
    /// <param name="invokeEnabled">Expose the built-in <c>invoke_tool</c> tool.</param>
    /// <param name="ranker">Optional search ranker; receives query and candidates.</param>
    /// <param name="resolver">Optional dynamic tool resolver.</param>
    public LLMToolCatalog(
        IEnumerable<LLMTool> tools,
        IEnumerable<DeferredToolGroup>? groups,
        IToolApprovalGate? approval = null,
        bool searchEnabled = false,
        bool invokeEnabled = false,
        Func<string, IReadOnlyList<LLMTool>, IReadOnlyList<LLMTool>>? ranker = null,
        Func<string, CancellationToken, ValueTask<LLMTool?>>? resolver = null)
    {
        ArgumentNullException.ThrowIfNull(tools);
        Approval = approval;
        _ranker = ranker;
        _resolver = resolver;
        var list = tools.ToArray();
        _base = new Dictionary<string, LLMTool>(StringComparer.Ordinal);
        foreach (var tool in list)
        {
            if (!_base.TryAdd(tool.Name, tool))
            {
                throw new ArgumentException($"duplicate tool name '{tool.Name}'", nameof(tools));
            }
        }
        _groups = new Dictionary<string, DeferredToolGroup>(StringComparer.Ordinal);
        if (groups is not null)
        {
            foreach (var group in groups)
            {
                if (string.IsNullOrWhiteSpace(group.GroupId))
                {
                    throw new ArgumentException("deferred group id must be non-empty", nameof(groups));
                }
                if (!_groups.TryAdd(group.GroupId, group))
                {
                    throw new ArgumentException($"duplicate group id '{group.GroupId}'", nameof(groups));
                }
            }
        }
        SearchEnabled = searchEnabled;
        InvokeEnabled = invokeEnabled;
        if (searchEnabled)
        {
            Reserve("search_tools", "search is enabled");
            _builtins["search_tools"] = CreateSearchTool();
        }
        if (invokeEnabled)
        {
            Reserve("invoke_tool", "invoke is enabled");
            _builtins["invoke_tool"] = CreateInvokeTool();
        }
        if (_groups.Count > 0)
        {
            Reserve("load_tools", "deferred groups are present");
            _builtins["load_tools"] = CreateLoadToolsTool();
        }
    }

    /// <summary>Discovers <see cref="ToolAttribute"/> methods on a target object as a catalog.</summary>
    public static LLMToolCatalog FromObject(
        object target,
        RuntimeResources? resources = null,
        IToolApprovalGate? approval = null) =>
        new(LLMTools.FromObject(target, resources), approval);

    /// <summary>All base tools in discovery order.</summary>
    public IReadOnlyList<LLMTool> Tools => _base.Values.ToArray();

    /// <summary>Optional approval gate.</summary>
    public IToolApprovalGate? Approval { get; }

    /// <summary>Deferred groups configured on this catalog.</summary>
    public IReadOnlyList<DeferredToolGroup> DeferredGroups => _groups.Values.ToArray();

    /// <summary>Ids of groups whose pools have been loaded.</summary>
    public IReadOnlyList<string> LoadedGroupIds => _loaded.Keys.ToArray();

    /// <summary>True when <c>search_tools</c> is exposed.</summary>
    public bool SearchEnabled { get; }

    /// <summary>True when <c>invoke_tool</c> is exposed.</summary>
    public bool InvokeEnabled { get; }

    /// <summary>Distinct non-null tool groups in ordinal order.</summary>
    public IReadOnlyList<string> Groups => Tools
        .Select(tool => tool.Group)
        .Where(group => !string.IsNullOrWhiteSpace(group))
        .Select(group => group!)
        .Distinct(StringComparer.Ordinal)
        .OrderBy(group => group, StringComparer.Ordinal)
        .ToArray();

    /// <summary>Creates a fresh-state copy suitable for one tool loop run.</summary>
    public LLMToolCatalog Fork(IEnumerable<LLMTool>? extraTools = null)
    {
        var merged = new List<LLMTool>(_base.Values);
        if (extraTools is not null)
        {
            foreach (var tool in extraTools)
            {
                if (_base.TryGetValue(tool.Name, out var existing) && !ReferenceEquals(existing, tool))
                {
                    throw new ArgumentException($"duplicate tool name '{tool.Name}'", nameof(extraTools));
                }
                if (!_base.ContainsKey(tool.Name))
                {
                    merged.Add(tool);
                }
            }
        }
        return new LLMToolCatalog(
            merged,
            _groups.Values,
            Approval,
            SearchEnabled,
            InvokeEnabled,
            _ranker,
            _resolver);
    }

    /// <summary>Finds a base tool by name, or null when unknown.</summary>
    public LLMTool? Find(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return _base.TryGetValue(name, out var tool) ? tool : null;
    }

    /// <summary>Finds an active, loaded or base tool without triggering lazy loading.</summary>
    public LLMTool? Peek(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (_base.TryGetValue(name, out var tool) ||
            _activated.TryGetValue(name, out tool) ||
            _resolved.TryGetValue(name, out tool))
        {
            return tool;
        }
        foreach (var pool in _loaded.Values)
        {
            if (pool.TryGetValue(name, out tool))
            {
                return tool;
            }
        }
        return null;
    }

    /// <summary>True when a deferred group has been loaded.</summary>
    public bool IsLoaded(string groupId) => _loaded.ContainsKey(groupId);

    /// <summary>Loads a deferred group and activates all or selected tools from it.</summary>
    public async ValueTask<IReadOnlyList<LLMTool>> LoadGroupAsync(
        string groupId,
        IEnumerable<string>? toolNames = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(groupId);
        if (!_groups.TryGetValue(groupId, out var group))
        {
            throw new KeyNotFoundException($"unknown tool group '{groupId}'");
        }
        if (!_loaded.TryGetValue(groupId, out var pool))
        {
            var loaded = await group.Loader(cancellationToken).ConfigureAwait(false);
            pool = new Dictionary<string, LLMTool>(StringComparer.Ordinal);
            foreach (var tool in loaded)
            {
                if (!pool.TryAdd(tool.Name, tool))
                {
                    throw new InvalidOperationException(
                        $"deferred group '{groupId}' returned duplicate tool '{tool.Name}'");
                }
            }
            _loaded[groupId] = pool;
        }
        var requested = toolNames?.Where(name => !string.IsNullOrWhiteSpace(name)).Distinct(StringComparer.Ordinal).ToArray();
        if (requested is null || requested.Length == 0)
        {
            foreach (var pair in pool)
            {
                _activated[pair.Key] = pair.Value;
            }
        }
        else
        {
            foreach (var name in requested)
            {
                if (!pool.TryGetValue(name, out var tool))
                {
                    throw new KeyNotFoundException($"unknown tool '{name}' in group '{groupId}'");
                }
                _activated[name] = tool;
            }
        }
        return (_base.Values.Concat(_activated.Values).Concat(_builtins.Values))
            .GroupBy(tool => tool.Name, StringComparer.Ordinal)
            .Select(grouping => grouping.Last())
            .ToArray();
    }

    /// <summary>Tools currently visible to the model, including catalog built-ins.</summary>
    public IReadOnlyList<LLMTool> VisibleTools()
    {
        var merged = new Dictionary<string, LLMTool>(StringComparer.Ordinal);
        foreach (var pair in _base)
        {
            merged[pair.Key] = pair.Value;
        }
        foreach (var pair in _activated)
        {
            merged[pair.Key] = pair.Value;
        }
        foreach (var pair in _builtins)
        {
            merged[pair.Key] = pair.Value;
        }
        return merged.Values.ToArray();
    }

    /// <summary>Known tool names across base, loaded, activated and deferred group metadata.</summary>
    public IReadOnlyList<string> KnownNames()
    {
        var names = new HashSet<string>(_base.Keys, StringComparer.Ordinal);
        names.UnionWith(_activated.Keys);
        names.UnionWith(_resolved.Keys);
        foreach (var pool in _loaded.Values)
        {
            names.UnionWith(pool.Keys);
        }
        foreach (var group in _groups.Values)
        {
            names.UnionWith(group.ToolNames);
        }
        return names.OrderBy(name => name, StringComparer.Ordinal).ToArray();
    }

    /// <summary>Returns a model-friendly description of an unknown tool with similar names.</summary>
    public string UnknownToolMessage(string name)
    {
        var known = KnownNames();
        var related = known.Where(item => item.Contains(name, StringComparison.Ordinal) ||
                                          name.Contains(item, StringComparison.Ordinal)).Take(10).ToArray();
        var suffix = related.Length > 0
            ? $" Similar: {string.Join(", ", related)}."
            : known.Count > 0 ? $" Available: {string.Join(", ", known.Take(20))}." : "";
        return $"Unknown tool '{name}'.{suffix}";
    }

    /// <summary>Filters tools by case-insensitive query over name, description, group and tags.</summary>
    public IReadOnlyList<LLMTool> Search(
        string? query = null,
        string? group = null,
        string? tag = null,
        bool includeDestructive = true)
    {
        IEnumerable<LLMTool> results = _base.Values.Concat(_activated.Values).Concat(_loaded.Values.SelectMany(pool => pool.Values))
            .GroupBy(tool => tool.Name, StringComparer.Ordinal).Select(grouping => grouping.Last());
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
                Contains(tool.Title, query!) ||
                Contains(tool.Description, query!) ||
                Contains(tool.WhenToUse, query!) ||
                Contains(tool.Group, query!) ||
                tool.Tags.Any(item => Contains(item, query!)) ||
                tool.Keywords.Any(item => Contains(item, query!)));
        }
        return results.ToArray();
    }

    /// <summary>Returns compact search records (no schemas unless requested).</summary>
    public IReadOnlyList<Dictionary<string, object?>> SearchResult(
        string query = "",
        string? group = null,
        IReadOnlyList<string>? tags = null,
        bool includeSchema = false,
        int limit = 10)
    {
        if (limit < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(limit), "limit must be >= 1");
        }
        var candidates = Search(query, group).ToList();
        if (tags is { Count: > 0 })
        {
            candidates = candidates.Where(tool => tags.All(tag =>
                tool.Tags.Contains(tag, StringComparer.OrdinalIgnoreCase))).ToList();
        }
        if (_ranker is not null)
        {
            candidates = _ranker(query, candidates).ToList();
        }
        return candidates.Take(limit).Select(tool =>
        {
            var item = new Dictionary<string, object?>
            {
                ["name"] = tool.Name,
                ["title"] = string.IsNullOrEmpty(tool.Title) ? tool.Name : tool.Title,
                ["description"] = tool.Description,
                ["group"] = tool.Group ?? "",
                ["tags"] = tool.Tags,
                ["keywords"] = tool.Keywords,
                ["when_to_use"] = tool.WhenToUse,
                ["requires_approval"] = tool.RequiresApproval,
                ["destructive"] = tool.Destructive,
                ["mutating"] = tool.Mutating || tool.Destructive,
            };
            if (includeSchema)
            {
                try
                {
                    using var schemaDoc = JsonDocument.Parse(tool.ParametersSchema);
                    item["schema"] = schemaDoc.RootElement.Clone();
                }
                catch (JsonException)
                {
                    item["schema"] = tool.ParametersSchema;
                }
            }
            return item;
        }).ToArray();
    }

    /// <summary>Returns selected tools (or all base tools) for an <see cref="LLMRequest"/>.</summary>
    public IReadOnlyList<LLMTool> Select(IEnumerable<string>? names = null)
    {
        if (names is null)
        {
            return Tools;
        }
        var selected = new List<LLMTool>();
        foreach (var name in names)
        {
            if (Peek(name) is not { } tool)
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
        var tool = Peek(name);
        if (tool is null && _resolver is not null)
        {
            tool = await _resolver(name, cancellationToken).ConfigureAwait(false);
            if (tool is not null)
            {
                _resolved[name] = tool;
            }
        }
        if (tool is null)
        {
            throw new KeyNotFoundException($"tool '{name}' not found");
        }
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

    private void Reserve(string name, string reason)
    {
        if (_base.ContainsKey(name))
        {
            throw new ArgumentException(
                $"tool name '{name}' is reserved when {reason}; rename the tool or disable that catalog feature");
        }
    }

    private LLMTool CreateSearchTool() => new()
    {
        Name = "search_tools",
        Description = "Search available tools by query, group or tag and return compact records.",
        ParametersSchema = "{\"type\":\"object\",\"properties\":{\"query\":{\"type\":\"string\"}," +
                           "\"group\":{\"type\":\"string\"},\"tag\":{\"type\":\"string\"}," +
                           "\"include_schema\":{\"type\":\"boolean\"},\"limit\":{\"type\":\"integer\"}}}",
        Handler = (argumentsJson, _, cancellationToken) =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var document = JsonDocument.Parse(string.IsNullOrWhiteSpace(argumentsJson) ? "{}" : argumentsJson);
            var root = document.RootElement;
            var query = GetString(root, "query") ?? "";
            var group = GetString(root, "group");
            var tag = GetString(root, "tag");
            var includeSchema = root.TryGetProperty("include_schema", out var schemaFlag) &&
                                schemaFlag.ValueKind == JsonValueKind.True;
            var limit = ReadInt(root, "limit", 10);
            var tags = string.IsNullOrWhiteSpace(tag) ? null : new[] { tag };
            var results = SearchResult(query, group, tags, includeSchema, Math.Clamp(limit, 1, 100));
            return ValueTask.FromResult<object?>(JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["total"] = results.Count,
                ["count"] = results.Count,
                ["items"] = results,
            }, JsonDefaults.Options));
        },
    };

    private LLMTool CreateInvokeTool() => new()
    {
        Name = "invoke_tool",
        Description = "Invoke any available catalog tool by name with a JSON arguments object.",
        ParametersSchema = "{\"type\":\"object\",\"properties\":{\"name\":{\"type\":\"string\"}," +
                           "\"arguments\":{\"type\":\"object\"}},\"required\":[\"name\"]}",
        Handler = async (argumentsJson, invocation, cancellationToken) =>
        {
            using var document = JsonDocument.Parse(string.IsNullOrWhiteSpace(argumentsJson) ? "{}" : argumentsJson);
            var root = document.RootElement;
            var name = GetString(root, "name") ?? throw new InvalidOperationException("name is required");
            var argsJson = root.TryGetProperty("arguments", out var args)
                ? args.GetRawText()
                : "{}";
            try
            {
                return await InvokeAsync(name, argsJson, invocation.Resources, cancellationToken).ConfigureAwait(false);
            }
            catch (KeyNotFoundException)
            {
                return UnknownToolMessage(name);
            }
        },
    };

    private LLMTool CreateLoadToolsTool() => new()
    {
        Name = "load_tools",
        Description = "Load a deferred tool group so selected tools become visible for the next round.",
        ParametersSchema = "{\"type\":\"object\",\"properties\":{\"group_id\":{\"type\":\"string\"}," +
                           "\"tool_names\":{\"type\":\"array\",\"items\":{\"type\":\"string\"}}}," +
                           "\"required\":[\"group_id\"]}",
        Handler = async (argumentsJson, _, cancellationToken) =>
        {
            using var document = JsonDocument.Parse(string.IsNullOrWhiteSpace(argumentsJson) ? "{}" : argumentsJson);
            var root = document.RootElement;
            var groupId = GetString(root, "group_id") ?? throw new InvalidOperationException("group_id is required");
            string[]? names = null;
            if (root.TryGetProperty("tool_names", out var requested) && requested.ValueKind == JsonValueKind.Array)
            {
                names = requested.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.String)
                    .Select(item => item.GetString()!).ToArray();
            }
            var visible = await LoadGroupAsync(groupId, names, cancellationToken).ConfigureAwait(false);
            var loadedNames = names
                               ?? (_loaded.TryGetValue(groupId, out var pool)
                                   ? pool.Keys.ToArray()
                                   : Array.Empty<string>());
            return JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["group_id"] = groupId,
                ["loaded"] = loadedNames,
                ["visible_tools"] = visible.Select(tool => tool.Name).ToArray(),
            }, JsonDefaults.Options);
        },
    };

    private static string? GetString(JsonElement root, string name) =>
        root.ValueKind == JsonValueKind.Object &&
        root.TryGetProperty(name, out var value) &&
        value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static int ReadInt(JsonElement root, string name, int fallback) =>
        root.ValueKind == JsonValueKind.Object &&
        root.TryGetProperty(name, out var value) &&
        value.ValueKind == JsonValueKind.Number &&
        value.TryGetInt32(out var parsed)
            ? parsed
            : fallback;

    private static bool Contains(string? text, string query) =>
        text is not null && text.Contains(query, StringComparison.OrdinalIgnoreCase);
}
