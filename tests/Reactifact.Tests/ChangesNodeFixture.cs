using Reactifact;

namespace Reactifact.Tests;

public sealed record ChangeSeed(string Text);

public sealed record ChangeAnswer(string Text);

public sealed record ChangeNote(string Text);

public static class ChangesNodeFixture
{
    [Node]
    public static Linked<ChangeNote> LinkedStep(Artifact<ChangeSeed> seed) =>
        new(new ChangeNote(seed.Data.Text), $"note:{seed.Id}", new ProvenanceLink(Relations.DerivedFrom, seed.Id));

    [Node]
    public static ArtifactDraft<ChangeNote> DraftStep(Artifact<ChangeSeed> seed) =>
        Artifact.Create(new ChangeNote(seed.Data.Text), $"draft:{seed.Id}");

    [Node]
    public static Updated<ChangeAnswer> UpdateStep(Artifact<ChangeAnswer> answer) =>
        new(answer.Id, new ChangeAnswer(answer.Data.Text.ToUpperInvariant()));

    [Node]
    public static Task<ChangeAnswer> Step(
        Artifact<ChangeSeed> seed,
        Changes changes,
        Progress progress)
    {
        progress.Report("Recording extra artifact…", ProgressKind.Agent);
        var noteId = $"note:{seed.Id}";
        changes.Create(new ChangeNote(seed.Data.Text.ToUpperInvariant()), noteId);
        changes.Link(noteId, Relations.DerivedFrom, seed.Id);
        return Task.FromResult(new ChangeAnswer("done:" + seed.Data.Text));
    }
}
