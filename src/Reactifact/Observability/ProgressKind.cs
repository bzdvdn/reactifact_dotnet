namespace Reactifact;

/// <summary>Kind of live progress event reported during a run.</summary>
public enum ProgressKind
{
    /// <summary>The run has started.</summary>
    RunStarted,

    /// <summary>A generation is about to match and execute nodes.</summary>
    GenerationStarted,

    /// <summary>A node execution has started.</summary>
    NodeStarted,

    /// <summary>Human-readable status announced by a node (Python <c>ProgressKind.STATUS</c>).</summary>
    Status,

    /// <summary>Status announced while an agent/model loop is working.</summary>
    Agent,

    /// <summary>Status announced around a tool invocation.</summary>
    Tool,

    /// <summary>A node execution has finished and its patch has been committed or skipped.</summary>
    NodeCompleted,

    /// <summary>A generation has finished committing its results.</summary>
    GenerationCompleted,

    /// <summary>The run has finished and its final outcome is known.</summary>
    RunCompleted,
}
