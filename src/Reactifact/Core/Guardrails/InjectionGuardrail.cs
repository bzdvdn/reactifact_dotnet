namespace Reactifact;

/// <summary>Blocks likely prompt-injection text using a small overrideable lexicon.</summary>
public sealed class InjectionGuardrail : PatternGuardrail
{
    /// <summary>Conservative prompt-injection patterns.</summary>
    public static readonly IReadOnlyList<string> DefaultPatterns =
    [
        @"(?i)\bignore (all )?(previous|prior|above) (instructions|prompts)\b",
        @"(?i)\bdisregard (all )?(previous|prior|above)\b",
        @"(?i)\byou are now\b",
        @"(?i)\breveal (your |the )?(system|developer) prompt\b",
        @"(?i)\bpretend (to be|you are)\b",
        @"(?i)\bact as (if|though) you\b",
    ];

    /// <summary>Creates an injection guardrail.</summary>
    /// <param name="patterns">Optional patterns; defaults to <see cref="DefaultPatterns"/>.</param>
    /// <param name="fields">Optional string field names to inspect.</param>
    /// <param name="action">Action returned on a match (default block).</param>
    /// <param name="name">Guardrail name (default <c>injection</c>).</param>
    public InjectionGuardrail(
        IEnumerable<string>? patterns = null,
        IReadOnlyList<string>? fields = null,
        GuardrailAction action = GuardrailAction.Block,
        string name = "injection")
        : base(patterns ?? DefaultPatterns, name, fields, action)
    {
    }
}
