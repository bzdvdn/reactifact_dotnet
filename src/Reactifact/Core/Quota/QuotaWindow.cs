namespace Reactifact;

/// <summary>One stored quota window: when it started and how much it consumed.</summary>
/// <param name="StartedAt">Start timestamp of the window.</param>
/// <param name="Usage">Consumption recorded in the window.</param>
public sealed record QuotaWindow(DateTimeOffset StartedAt, QuotaUsage Usage);
