namespace Reactifact.DevOps;

/// <summary>Domain input: a free-form ops complaint from the user.</summary>
public sealed record UserRequest(string Text);

/// <summary>Domain value produced by routing: which specialist should investigate and where.</summary>
public sealed record RoutedProblem(string Domain, string Question, string Target);

/// <summary>Domain value produced by a specialist investigation.</summary>
public sealed record InvestigationReport(
    string Domain,
    string Question,
    string Summary,
    IReadOnlyList<string> Evidence);

/// <summary>Final user-facing reply assembled from an investigation report.</summary>
public sealed record FinalReply(string Text);
