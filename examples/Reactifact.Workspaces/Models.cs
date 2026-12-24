namespace Reactifact.WorkspacesExample;

/// <summary>Research workspace question (seeded for each chat turn).</summary>
public sealed record ResearchQuestion(string Text, string SessionId = "");

/// <summary>Research workspace answer artifact.</summary>
public sealed record ResearchReply(string Text);
