namespace Reactifact.A2A;
/// <summary>Params for <c>message/send</c> and <c>message/stream</c>.</summary>
public sealed record A2AMessageSendParams
{
    /// <summary>Message to send.</summary>
    public required A2AMessage Message { get; init; }
    /// <summary>Optional configuration.</summary>
    public IReadOnlyDictionary<string, object?>? Configuration { get; init; }
    /// <summary>Optional metadata.</summary>
    public IReadOnlyDictionary<string, object?> Metadata { get; init; } = new Dictionary<string, object?>();
}
