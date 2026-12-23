using System.Text.RegularExpressions;

namespace Reactifact;

/// <summary>Matches string fields against regex patterns and blocks or flags a hit.</summary>
public class PatternGuardrail : IGuardrail
{
    private readonly IReadOnlyList<(Regex Pattern, string Source)> _patterns;
    private readonly IReadOnlyList<string>? _fields;

    /// <summary>Creates a pattern guardrail.</summary>
    /// <param name="patterns">Regex patterns to search for.</param>
    /// <param name="name">Guardrail name (default <c>pattern</c>).</param>
    /// <param name="fields">Optional string field names to inspect.</param>
    /// <param name="action">Decision action returned on a match (default violation).</param>
    public PatternGuardrail(
        IEnumerable<string> patterns,
        string name = "pattern",
        IReadOnlyList<string>? fields = null,
        GuardrailAction action = GuardrailAction.Violation)
    {
        ArgumentNullException.ThrowIfNull(patterns);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var list = patterns.ToArray();
        if (list.Length == 0)
        {
            throw new ArgumentException("at least one pattern is required", nameof(patterns));
        }
        _patterns = list.Select(pattern => (Compile(pattern), pattern)).ToArray();
        _fields = fields;
        Name = name;
        Action = action;
    }

    /// <inheritdoc />
    public string Name { get; }

    /// <summary>Action returned when a pattern matches.</summary>
    public GuardrailAction Action { get; }

    /// <inheritdoc />
    public GuardrailDecision Check(object? data, IReadOnlyContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        foreach (var (field, value) in GuardrailPayload.StringFields(data, _fields))
        {
            foreach (var (pattern, source) in _patterns)
            {
                if (!pattern.IsMatch(value))
                {
                    continue;
                }
                var where = string.IsNullOrEmpty(field) ? "" : $" in '{field}'";
                return new GuardrailDecision
                {
                    Action = Action,
                    Reason = $"matched '{source}'{where}",
                    Guardrail = Name,
                };
            }
        }
        return new GuardrailDecision { Guardrail = Name };
    }

    private static Regex Compile(string pattern)
    {
        var options = RegexOptions.CultureInvariant;
        var raw = pattern;
        if (raw.StartsWith("(?i)", StringComparison.Ordinal))
        {
            options |= RegexOptions.IgnoreCase;
            raw = raw[4..];
        }
        return new Regex(raw, options);
    }
}
