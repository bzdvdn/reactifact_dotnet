namespace Reactifact.CrewExample;

/// <summary>Support ticket input.</summary>
public sealed record Ticket(string Text);

/// <summary>Policy analyst result.</summary>
public sealed record PolicyCheck(string Topic, bool Covered);

/// <summary>Decision-maker verdict and reason.</summary>
public sealed record Decision(string Verdict, string Reason);

/// <summary>Support writer reply.</summary>
public sealed record Reply(string Text);
