namespace Reactifact.A2A;
/// <summary>A2A discovery card served at <c>/.well-known/agent-card.json</c>.</summary>
public sealed record AgentCard
{
    /// <summary>Protocol version.</summary>
    public string ProtocolVersion { get; init; } = "0.3.0";
    /// <summary>Agent name.</summary>
    public string Name { get; init; } = "";
    /// <summary>Description.</summary>
    public string Description { get; init; } = "";
    /// <summary>JSON-RPC endpoint URL.</summary>
    public string Url { get; init; } = "";
    /// <summary>Agent version.</summary>
    public string Version { get; init; } = "0.1.0";
    /// <summary>Capabilities.</summary>
    public AgentCapabilities Capabilities { get; init; } = new();
    /// <summary>Default input MIME modes.</summary>
    public IReadOnlyList<string> DefaultInputModes { get; init; } = ["text/plain"];
    /// <summary>Default output MIME modes.</summary>
    public IReadOnlyList<string> DefaultOutputModes { get; init; } = ["text/plain"];
    /// <summary>Advertised skills.</summary>
    public IReadOnlyList<AgentSkill> Skills { get; init; } = [];
    /// <summary>Optional provider metadata.</summary>
    public AgentProvider? Provider { get; init; }
    /// <summary>Optional documentation URL.</summary>
    public string? DocumentationUrl { get; init; }
}
