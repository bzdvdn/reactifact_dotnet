using System.Text.Json;
using Reactifact.AI;

namespace Reactifact.ChatMcp;

/// <summary>One deterministic in-memory catalog item shared by chat and MCP tools.</summary>
public sealed record CatalogItem(string Id, string Description);

/// <summary>Tiny deterministic product catalog (no LLM, no external service).</summary>
public sealed class Catalog
{
    private readonly IReadOnlyList<CatalogItem> _items;

    /// <summary>Creates a catalog over an ordered item list.</summary>
    public Catalog(IEnumerable<CatalogItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        _items = items.ToArray();
    }

    /// <summary>Default demo catalog used by the chat flow and MCP tools.</summary>
    public static Catalog Default { get; } = new(
    [
        new CatalogItem("tea", "Green tea, loose leaf, 100 g"),
        new CatalogItem("mug", "Ceramic mug, 350 ml"),
        new CatalogItem("kettle", "Gooseneck kettle, 1 l"),
        new CatalogItem("filter", "Paper filters, 100 pcs"),
    ]);

    /// <summary>Matches item ids and descriptions by case-insensitive substring.</summary>
    public IReadOnlyList<CatalogItem> Search(string query)
    {
        var needle = (query ?? "").Trim();
        if (needle.Length == 0)
        {
            return [];
        }
        return _items
            .Where(item =>
                item.Id.Contains(needle, StringComparison.OrdinalIgnoreCase) ||
                item.Description.Contains(needle, StringComparison.OrdinalIgnoreCase))
            .ToArray();
    }

    /// <summary>Looks up one item by id, or returns null when unknown.</summary>
    public CatalogItem? Get(string itemId)
    {
        var key = (itemId ?? "").Trim();
        return _items.FirstOrDefault(item => string.Equals(item.Id, key, StringComparison.OrdinalIgnoreCase));
    }
}

/// <summary>MCP tool definitions over the shared demo catalog.</summary>
public static class CatalogTools
{
    /// <summary>Creates the <c>search_catalog</c> and <c>get_catalog_item</c> tools.</summary>
    public static IReadOnlyList<LLMTool> Create(Catalog? catalog = null)
    {
        catalog ??= Catalog.Default;
        return
        [
            new LLMTool
            {
                Name = "search_catalog",
                Description = "Search the demo catalog by item id or description.",
                Title = "Search catalog",
                Tags = ["catalog", "read"],
                ParametersSchema = """
                    {"type":"object","properties":{"query":{"type":"string","description":"Query to search for."}},"required":["query"]}
                    """,
                Handler = (argumentsJson, _, _) =>
                {
                    var query = ReadString(argumentsJson, "query");
                    var matches = catalog.Search(query)
                        .Select(item => $"{item.Id}: {item.Description}")
                        .ToArray();
                    var payload = JsonSerializer.Serialize(new Dictionary<string, object?>
                    {
                        ["query"] = query,
                        ["matches"] = matches,
                    }, JsonDefaults.Options);
                    return ValueTask.FromResult<object?>(payload);
                },
            },
            new LLMTool
            {
                Name = "get_catalog_item",
                Description = "Return one catalog item, or an application-level {\"error\": ...}.",
                Title = "Get catalog item",
                Tags = ["catalog", "read"],
                ParametersSchema = """
                    {"type":"object","properties":{"item_id":{"type":"string","description":"Catalog item id."}},"required":["item_id"]}
                    """,
                Handler = (argumentsJson, _, _) =>
                {
                    var itemId = ReadString(argumentsJson, "item_id");
                    var item = catalog.Get(itemId);
                    var payload = item is null
                        ? JsonSerializer.Serialize(new Dictionary<string, object?>
                        {
                            ["error"] = $"unknown item: {itemId}",
                        }, JsonDefaults.Options)
                        : JsonSerializer.Serialize(new Dictionary<string, object?>
                        {
                            ["item_id"] = itemId,
                            ["description"] = item.Description,
                        }, JsonDefaults.Options);
                    return ValueTask.FromResult<object?>(payload);
                },
            },
        ];
    }

    private static string ReadString(string argumentsJson, string name)
    {
        try
        {
            using var document = JsonDocument.Parse(string.IsNullOrWhiteSpace(argumentsJson) ? "{}" : argumentsJson);
            return document.RootElement.ValueKind == JsonValueKind.Object &&
                   document.RootElement.TryGetProperty(name, out var value) &&
                   value.ValueKind == JsonValueKind.String
                ? value.GetString() ?? ""
                : "";
        }
        catch (JsonException)
        {
            return "";
        }
    }
}
