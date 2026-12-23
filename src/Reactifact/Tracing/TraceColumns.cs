namespace Reactifact;

/// <summary>Preset <see cref="TraceColumn"/> collections.</summary>
public static class TraceColumns
{
    /// <summary>Timeline-backed chat columns: user/assistant messages and HITL question/answer.</summary>
    public static IReadOnlyList<TraceColumn> Chat() =>
    [
        new TraceColumn
        {
            Label = "User message",
            Field = "user_message",
            Source = TraceColumnSource.Timeline,
        },
        new TraceColumn
        {
            Label = "Assistant message",
            Field = "assistant_message",
            Source = TraceColumnSource.Timeline,
        },
        new TraceColumn
        {
            Label = "HITL question",
            Field = "hitl_question",
            Source = TraceColumnSource.Timeline,
        },
        new TraceColumn
        {
            Label = "HITL answer",
            Field = "hitl_answer",
            Source = TraceColumnSource.Timeline,
        },
    ];
}
