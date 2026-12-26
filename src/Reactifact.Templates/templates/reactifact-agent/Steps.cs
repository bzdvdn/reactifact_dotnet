using Reactifact;

namespace ReactifactAgentTemplate;

/// <summary>Typed [Node] steps; the Reactifact source generator binds inputs without reflection.</summary>
public static class Steps
{
    [Node]
    public static Linked<Answer> BuildAnswer(Question question, Progress progress)
    {
        progress.Report("Building answer…", ProgressKind.Agent);
        return new Linked<Answer>(
            new Answer($"Reactifact received: {question.Text}"),
            id: "answer:main");
    }
}
