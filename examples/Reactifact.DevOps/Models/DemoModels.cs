namespace Reactifact.DevOps;

/// <summary>Free-form note used by the branch/merge demo.</summary>
public sealed record Note(string Text);

/// <summary>Barrier artifact emitted after branch reports are merged.</summary>
public sealed record MergeSignal;
