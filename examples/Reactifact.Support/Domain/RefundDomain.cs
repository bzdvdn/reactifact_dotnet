using System.Globalization;

namespace Reactifact.Support;

/// <summary>Pure refund decision rules and money formatting.</summary>
public static class SupportDomain
{
    /// <summary>Computes a deterministic refund decision from an order and policy.</summary>
    public static Decision Decide(Order order, Policy policy)
    {
        ArgumentNullException.ThrowIfNull(order);
        ArgumentNullException.ThrowIfNull(policy);
        if (order.Status == "missing_id")
        {
            return Base(false, false, 0, "I can help with a refund, but I need an order id (for example ORD-1042).");
        }
        if (order.Status == "not_found")
        {
            return Base(false, false, 0, $"I couldn't find order {order.OrderId}. Please check the id and try again.");
        }
        if (order.Status != "delivered")
        {
            return Base(false, false, 0,
                $"Order {order.OrderId} is {order.Status.Replace('_', ' ')}, so it is not ready for a refund yet.");
        }
        if (order.DaysSinceDelivery > policy.WindowDays)
        {
            return Base(false, false, 0,
                $"Order {order.OrderId} was delivered {order.DaysSinceDelivery} days ago, " +
                $"outside the {policy.WindowDays}-day refund window.");
        }
        var needsApproval = order.Total > policy.AutoRefundLimit;
        var reason = needsApproval
            ? $"{Money(order.Total, order.Currency)} exceeds the " +
              $"{Money(policy.AutoRefundLimit, order.Currency)} auto-approval limit."
            : $"The order is inside the {policy.WindowDays}-day window; " +
              $"the refund is {Money(order.Total, order.Currency)}.";
        return Base(!needsApproval, needsApproval, order.Total, reason);

        Decision Base(bool approved, bool needs, double amount, string text) => new()
        {
            OrderId = order.OrderId,
            QueryId = order.QueryId,
            Approved = approved,
            NeedsApproval = needs,
            Amount = amount,
            Currency = order.Currency,
            Reason = text,
            WindowDays = policy.WindowDays,
            AutoRefundLimit = policy.AutoRefundLimit,
            PolicyVersion = policy.PolicyVersion,
            RefundKey = RefundKey(order.OrderId),
        };
    }

    /// <summary>External refund idempotency key derived only from the business order id.</summary>
    public static string RefundKey(string orderId) => $"refund:{orderId}";

    /// <summary>Formats a money amount with its currency symbol.</summary>
    public static string Money(double amount, string currency)
    {
        var symbol = currency switch
        {
            "USD" => "$",
            "EUR" => "€",
            "GBP" => "£",
            _ => currency + " ",
        };
        return symbol + amount.ToString("N2", CultureInfo.InvariantCulture);
    }
}
