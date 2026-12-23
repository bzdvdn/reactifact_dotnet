namespace Reactifact.KnowledgeExample;

public interface IKnowledgeRouteResult;

public sealed record UserQuery(string Text, string SessionId = "");

public sealed record ChatReply(string QueryId, string Text, string Kind = "direct") : IKnowledgeRouteResult;

public sealed record ResearchTurn(string QueryId, string Text, string Status = "researching") : IKnowledgeRouteResult;

public sealed record SearchDone(string QueryId);

public sealed record TypedDoc(string SourceId, string Path, string Content, string QueryId = "", double Score = 0.0);

public sealed record Evidence(string QueryId, string Text, string Source, double Score = 0.0);

public sealed record Claim(
    string QueryId,
    string Text,
    double Confidence = 0.0,
    string Status = "unverified",
    bool Conflict = false);

public sealed record Spreadsheet(
    string SourceId,
    string Path,
    IReadOnlyList<string> Columns,
    IReadOnlyList<IReadOnlyList<string>> Rows,
    string QueryId = "");

public sealed record Calculation(
    string QueryId,
    string Description,
    double Value,
    string Column = "",
    int Rows = 0);

public sealed record Answer(string QueryId, string Text, IReadOnlyList<string>? Sources = null)
{
    public IReadOnlyList<string> Sources { get; init; } = Sources ?? [];
}

public sealed record AnswerBody(string Text = "");
