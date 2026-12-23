namespace Reactifact.AI;

/// <summary>How a tool loop produces a final answer after its budget or round limit is exhausted.</summary>
public enum ToolLoopFinalAnswerMode
{
    /// <summary>Make one additional model call without tools to force a plain-text answer.</summary>
    Always,

    /// <summary>Stop without another model call and return an empty answer.</summary>
    Never,

    /// <summary>Stop without another model call and return the last usable assistant text.</summary>
    LastText,
}
