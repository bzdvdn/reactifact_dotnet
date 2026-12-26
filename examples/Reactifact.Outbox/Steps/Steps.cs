namespace Reactifact.OutboxExample;

/// <summary>Typed steps for the outbox example.</summary>
internal static class OutboxSteps
{
    [Node]
    public static Linked<Receipt> ProcessOrder(Artifact<Order> order, Outbox outbox)
    {
        Enqueue(order, outbox);
        return new Linked<Receipt>(new Receipt(order.Data.Id, $"order {order.Data.Id} confirmed"), $"receipt:{order.Data.Id}");
    }

    [Node]
    public static Linked<Receipt> ProcessOrderMirror(Artifact<Order> order, Outbox outbox)
    {
        Enqueue(order, outbox);
        return new Linked<Receipt>(new Receipt(order.Data.Id, $"order {order.Data.Id} confirmed"), $"receipt:{order.Data.Id}");
    }

    private static void Enqueue(Artifact<Order> order, Outbox outbox)
    {
        outbox.Enqueue(
            new NotifyPayload(order.Data.Customer, order.Data.Id, order.Data.Total),
            $"notify:{order.Data.Id}",
            kind: "notify",
            id: $"action:notify:{order.Data.Id}");
    }
}
