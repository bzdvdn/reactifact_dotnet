namespace Reactifact.A2A;
/// <summary>Skill advertised by an A2A agent card.</summary>
public sealed record AgentSkill
{
    /// <summary>Skill id.</summary>
    public string Id { get; init; } = "";
    /// <summary>Skill name.</summary>
    public string Name { get; init; } = "";
    /// <summary>Description.</summary>
    public string Description { get; init; } = "";
    /// <summary>Tags.</summary>
    public IReadOnlyList<string> Tags { get; init; } = [];
    /// <summary>Example prompts.</summary>
    public IReadOnlyList<string>? Examples { get; init; }
    /// <summary>Input MIME modes.</summary>
    public IReadOnlyList<string>? InputModes { get; init; }
    /// <summary>Output MIME modes.</summary>
    public IReadOnlyList<string>? OutputModes { get; init; }
}
