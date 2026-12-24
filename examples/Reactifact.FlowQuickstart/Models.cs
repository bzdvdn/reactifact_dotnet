namespace Reactifact.FlowQuickstartExample;
/// <summary>Support ticket input.</summary>
public sealed record Ticket(string Text);
/// <summary>Policy check output.</summary>
public sealed record PolicyCheck(string Topic, bool Covered);
/// <summary>Decision output.</summary>
public sealed record Decision(string Verdict);
/// <summary>Final reply linked to its supporting decision.</summary>
public sealed record Reply(string Text);
