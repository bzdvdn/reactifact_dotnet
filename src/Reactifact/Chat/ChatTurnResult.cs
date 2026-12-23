namespace Reactifact;

/// <summary>Terminal result of one chat turn.</summary>
/// <param name="SessionId">Session id used for the turn.</param>
/// <param name="Reply">Assistant reply text.</param>
/// <param name="Waiting">True when the flow is paused on a pending human question.</param>
/// <param name="PendingQuestion">Pending question text, when waiting.</param>
/// <param name="Hash">Final context hash.</param>
/// <param name="Outcome">Runtime outcome.</param>
/// <param name="Data">Optional transport/UI projection produced by <see cref="ChatConfig.DataFactory"/>.</param>
public sealed record ChatTurnResult(
    string SessionId,
    string Reply,
    bool Waiting,
    string? PendingQuestion,
    string Hash,
    RunOutcome Outcome,
    object? Data = null);
