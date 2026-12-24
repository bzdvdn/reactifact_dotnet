using System.Text.Json;
using System.Text.RegularExpressions;
using Reactifact;
using Reactifact.AI;

namespace Reactifact.Support;

public sealed class OrderRepository
{
    private static readonly Regex OrderIdPattern = new(@"\bORD-\d+\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private readonly Dictionary<string, Order> _orders;

    public OrderRepository(string path)
    {
        using var stream = File.OpenRead(path);
        using var document = JsonDocument.Parse(stream);
        _orders = new Dictionary<string, Order>(StringComparer.Ordinal);
        foreach (var row in document.RootElement.EnumerateArray())
        {
            var order = new Order
            {
                OrderId = row.GetProperty("order_id").GetString() ?? "",
                Customer = row.TryGetProperty("customer", out var customer) ? customer.GetString() ?? "" : "",
                Item = row.TryGetProperty("item", out var item) ? item.GetString() ?? "" : "",
                Total = row.TryGetProperty("total", out var total) ? total.GetDouble() : 0,
                Currency = row.TryGetProperty("currency", out var currency) ? currency.GetString() ?? "USD" : "USD",
                Status = row.TryGetProperty("status", out var status) ? status.GetString() ?? "delivered" : "delivered",
                DaysSinceDelivery = row.TryGetProperty("days_since_delivery", out var days) ? days.GetInt32() : 0,
            };
            _orders[order.OrderId.ToUpperInvariant()] = order;
        }
    }

    public Order? Get(string orderId) =>
        _orders.TryGetValue(orderId.Trim().ToUpperInvariant(), out var order) ? order : null;

    public static string OrderIdIn(string text)
    {
        var match = OrderIdPattern.Match(text ?? "");
        return match.Success ? match.Value.ToUpperInvariant() : "";
    }
}

public sealed class PolicyBook
{
    public PolicyBook(string dataDir)
    {
        var rulesPath = Path.Combine(dataDir, "policy.json");
        using var stream = File.OpenRead(rulesPath);
        using var document = JsonDocument.Parse(stream);
        var root = document.RootElement;
        WindowDays = root.TryGetProperty("window_days", out var window) ? window.GetInt32() : 30;
        AutoRefundLimit = root.TryGetProperty("auto_refund_limit", out var limit) ? limit.GetDouble() : 100;
        Currency = root.TryGetProperty("currency", out var currency) ? currency.GetString() ?? "USD" : "USD";
        ApprovalTtlSeconds = root.TryGetProperty("approval_ttl_seconds", out var ttl)
            ? ttl.GetInt32()
            : 3600;
        PolicyVersion = ContextHashing.DataHash(new Dictionary<string, object?>
        {
            ["window_days"] = WindowDays,
            ["auto_refund_limit"] = AutoRefundLimit,
            ["currency"] = Currency,
        })[..16];
        Text = File.ReadAllText(Path.Combine(dataDir, "policy.md"));
    }

    public int WindowDays { get; }
    public double AutoRefundLimit { get; }
    public string Currency { get; }
    public string PolicyVersion { get; }
    public int ApprovalTtlSeconds { get; }
    public string Text { get; }

    public ValueTask<Policy> LookupAsync(string text, string orderId, string queryId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(new Policy
        {
            OrderId = orderId,
            QueryId = queryId,
            Text = Text,
            Citations = ["policy.md"],
            WindowDays = WindowDays,
            AutoRefundLimit = AutoRefundLimit,
            Currency = Currency,
            PolicyVersion = PolicyVersion,
            ApprovalTtlSeconds = ApprovalTtlSeconds,
        });
    }
}

public sealed class OrderTools
{
    [Tool(Name = "fetch_order", Description = "Fetch one order from the local CRM")]
    public Order? FetchOrder(string orderId, [Injected] OrderRepository orders)
    {
        ArgumentNullException.ThrowIfNull(orders);
        return orders.Get(orderId);
    }
}
