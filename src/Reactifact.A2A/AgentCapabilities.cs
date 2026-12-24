namespace Reactifact.A2A;
/// <summary>Capabilities advertised by an A2A agent card.</summary>
public sealed record AgentCapabilities
{
    /// <summary>Streaming support.</summary>
    public bool Streaming { get; init; }
    /// <summary>Push notification support.</summary>
    public bool PushNotifications { get; init; }
    /// <summary>State transition history support.</summary>
    public bool StateTransitionHistory { get; init; }
}
