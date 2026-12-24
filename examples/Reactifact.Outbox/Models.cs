namespace Reactifact.OutboxExample;

/// <summary>Order input artifact.</summary>
public sealed record Order(string Id, string Customer, double Total);

/// <summary>Confirmation artifact produced by the order step.</summary>
public sealed record Receipt(string OrderId, string Text);

/// <summary>Typed outbox payload delivered to the fake notification service.</summary>
public sealed record NotifyPayload(string To, string Order, double Total);
