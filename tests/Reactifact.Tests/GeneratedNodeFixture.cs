using Reactifact;

namespace Reactifact.Tests;

public sealed record GeneratedSeed(string Text);
public sealed record GeneratedAnswer(string Text);
public sealed record GeneratedNotice(string Text);

public static class GeneratedArtifactFixture
{
    [Node]
    public static GeneratedAnswer Read(Artifact<GeneratedSeed> seed) => new(seed.Data.Text);
}

public sealed class GeneratedService(string prefix)
{
    public string Prefix { get; } = prefix;
    public string Format(string value) => Prefix + ":" + value;
}

public static class GeneratedNodeFixture
{
    [Node]
    private static async Task<GeneratedAnswer?> Step(
        [FromInput("seed")] GeneratedSeed seed,
        Progress progress,
        Outbox outbox,
        Human<GeneratedAnswer> human,
        GeneratedService service,
        CancellationToken cancellationToken)
    {
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        progress.Report("Generated step running…", ProgressKind.Agent);
        if (seed.Text == "ask")
        {
            human.Ask<GeneratedNotice>("Approve generated step?", QuestionKind.Approval, id: "generated:question");
            return null;
        }
        outbox.Enqueue(new GeneratedNotice("notify:" + seed.Text), "generated:" + seed.Text);
        return new GeneratedAnswer(service.Format(seed.Text));
    }

    public static Func<GeneratedSeed, Progress, Outbox, Human<GeneratedAnswer>, GeneratedService, CancellationToken, Task<GeneratedAnswer?>> Handler =>
        Step;
}
