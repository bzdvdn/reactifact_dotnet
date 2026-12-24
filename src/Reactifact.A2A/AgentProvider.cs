namespace Reactifact.A2A;
/// <summary>Agent provider metadata.</summary>
public sealed record AgentProvider
{
    /// <summary>Organization name.</summary>
    public string Organization { get; init; } = "";
    /// <summary>Provider URL.</summary>
    public string Url { get; init; } = "";
}
