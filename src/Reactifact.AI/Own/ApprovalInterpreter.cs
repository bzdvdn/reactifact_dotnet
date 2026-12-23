namespace Reactifact.AI;

/// <summary>
/// Deterministic approval-message interpreter (yes/approve/ok vs
/// no/deny/reject; also a few Russian forms). Returns
/// <see cref="ApprovalInterpretation.Approved"/> = null when clarification is needed.
/// </summary>
public static class ApprovalInterpreter
{
    private static readonly string[] ApproveWords =
    [
        "yes", "approve", "approved", "ok", "okay", "confirm", "allow", "ship it",
        "да", "подтверждаю", "разрешаю", "согласен", "согласна",
    ];

    private static readonly string[] DenyWords =
    [
        "no", "deny", "denied", "reject", "decline", "cancel", "stop",
        "нет", "отклоняю", "запрещаю", "отмена",
    ];

    /// <summary>Interprets one human answer and binds it to a policy hash.</summary>
    /// <param name="message">Human reply text.</param>
    /// <param name="policy">Optional approval policy description used for the hash.</param>
    public static ApprovalInterpretation Interpret(string message, string? policy = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        var text = message.Trim();
        var lower = text.ToLowerInvariant();
        var hash = Hashing.ShortHash(policy ?? "default-approval-policy");
        foreach (var word in DenyWords)
        {
            if (ContainsWord(lower, word))
            {
                return new ApprovalInterpretation(false, text, hash);
            }
        }
        foreach (var word in ApproveWords)
        {
            if (ContainsWord(lower, word))
            {
                return new ApprovalInterpretation(true, text, hash);
            }
        }
        return new ApprovalInterpretation(null, "Clarify: reply yes/approve or no/deny.", hash);
    }

    private static bool ContainsWord(string text, string word)
    {
        var index = text.IndexOf(word, StringComparison.Ordinal);
        while (index >= 0)
        {
            var before = index == 0 || !char.IsLetterOrDigit(text[index - 1]);
            var end = index + word.Length;
            var after = end >= text.Length || !char.IsLetterOrDigit(text[end]);
            if (before && after)
            {
                return true;
            }
            index = text.IndexOf(word, index + 1, StringComparison.Ordinal);
        }
        return false;
    }
}
