namespace Reactifact;

/// <summary>A Claude-Skills-shaped instruction (name, description, body) loaded from Markdown.</summary>
/// <param name="Name">Skill name from frontmatter.</param>
/// <param name="Description">When-to-use description from frontmatter.</param>
/// <param name="Body">Procedural instruction body.</param>
public sealed record Skill(string Name, string Description, string Body);
