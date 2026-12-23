namespace Reactifact;

/// <summary>A typed question addressed to a human (HITL).</summary>
public sealed record PendingQuestion
{
    /// <summary>The question text shown to the human.</summary>
    public string Question { get; init; } = "";

    /// <summary>Question kind, for example <c>approval</c> or <c>general</c>.</summary>
    public QuestionKind Kind { get; init; } = QuestionKind.General;

    /// <summary>Stable type id of the expected answer artifact.</summary>
    public string AnswerTypeId { get; init; } = "";

    /// <summary>Optional structured notes attached to the question.</summary>
    public IReadOnlyDictionary<string, object?>? Notes { get; init; }

    /// <summary>Lifecycle status: <c>pending</c>, <c>resolved</c> or <c>answered</c>.</summary>
    public QuestionStatus Status { get; init; } = QuestionStatus.Pending;

    /// <summary>The raw answer supplied to <see cref="Context.ResolveQuestion"/>.</summary>
    public object? Resolution { get; init; }
}
