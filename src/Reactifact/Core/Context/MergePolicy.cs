namespace Reactifact;

/// <summary>Conflict resolution policy for <see cref="Context.Merge(Context, MergePolicy)"/>.</summary>
public enum MergePolicy
{
    /// <summary>Throw <see cref="MergeConflictException"/> when the same artifact id has different content.</summary>
    FailOnConflict,

    /// <summary>Keep the artifact content of the current context.</summary>
    PreferCurrent,

    /// <summary>Take the artifact content of the merged (other) context.</summary>
    PreferOther,
}
