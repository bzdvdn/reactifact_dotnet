namespace Reactifact;

/// <summary>Blocks or flags text matching a caller-supplied deny list.</summary>
public sealed class DenyListGuardrail : PatternGuardrail
{
    /// <summary>Creates a deny-list guardrail.</summary>
    /// <param name="patterns">Regex patterns to deny.</param>
    /// <param name="fields">Optional string field names to inspect.</param>
    /// <param name="action">Action returned on a match (default block).</param>
    /// <param name="name">Guardrail name (default <c>deny_list</c>).</param>
    public DenyListGuardrail(
        IEnumerable<string> patterns,
        IReadOnlyList<string>? fields = null,
        GuardrailAction action = GuardrailAction.Block,
        string name = "deny_list")
        : base(patterns, name, fields, action)
    {
    }
}
