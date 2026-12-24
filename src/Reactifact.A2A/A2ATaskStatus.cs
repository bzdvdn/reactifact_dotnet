namespace Reactifact.A2A;
/// <summary>Status of an A2A task.</summary>
public sealed record A2ATaskStatus
{
    /// <summary>State: submitted, working, input-required, completed, canceled, failed, rejected, auth-required or unknown.</summary>
    public string State { get; init; } = "submitted";
    /// <summary>Optional status message.</summary>
    public A2AMessage? Message { get; init; }
    /// <summary>Optional timestamp.</summary>
    public string? Timestamp { get; init; }
}
