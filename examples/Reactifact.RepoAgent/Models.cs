namespace Reactifact.RepoAgentExample;

/// <summary>Repository agent ticket.</summary>
public sealed record Ticket(string Text);

/// <summary>Change report produced after the agent finishes.</summary>
public sealed record ChangeReport(string Summary, IReadOnlyList<string> Commits);
