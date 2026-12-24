namespace Reactifact.ForkLabExample;

/// <summary>Research question and domain context carried by every model prompt.</summary>
public sealed record Question(string Text, string Topic = "thermal energy recovery in HVAC design");

/// <summary>Shared base artifact edited on both forks to demonstrate explicit merge conflicts.</summary>
public sealed record SharedBudget(int Tokens = 100);

/// <summary>Strategy trigger created inside each fork.</summary>
public sealed record Strategy(string Branch, string Kind);

/// <summary>Structured LLM wording of one finding.</summary>
public sealed record EvidenceBody(string Text);

/// <summary>One finding produced on a branch.</summary>
public sealed record Evidence(string Branch, string Source, string Text, double Score);

/// <summary>Trigger created after the forks are merged.</summary>
public sealed record Review(string BaseOn = "merged");

/// <summary>Structured LLM synthesis of the merged evidence.</summary>
public sealed record AnswerBody(string Text);

/// <summary>Final answer: sources are deterministic; wording may be LLM-generated.</summary>
public sealed record Answer(string Text, IReadOnlyList<string> Sources);
