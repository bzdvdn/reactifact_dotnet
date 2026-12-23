namespace Reactifact;

/// <summary>Relation direction used by <see cref="TraceColumnScope.RelatedRun"/> columns.</summary>
public enum TraceColumnFollow
{
    /// <summary>No related-run following.</summary>
    None,

    /// <summary>From an answer run back to the ask run that created the question.</summary>
    ResumedQuestion,

    /// <summary>From an ask run forward to the run that answered the question.</summary>
    AnsweredQuestion,
}
