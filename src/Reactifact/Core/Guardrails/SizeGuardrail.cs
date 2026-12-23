namespace Reactifact;

/// <summary>Blocks a string field longer than a configured character limit.</summary>
public sealed class SizeGuardrail : IGuardrail
{
    /// <summary>Creates a size guardrail.</summary>
    /// <param name="maxChars">Maximum allowed length.</param>
    /// <param name="field">Field to inspect (default <c>text</c>, case-insensitive).</param>
    /// <param name="action">Action returned when too long (default violation).</param>
    /// <param name="name">Guardrail name (default <c>size</c>).</param>
    public SizeGuardrail(
        int maxChars,
        string field = "text",
        GuardrailAction action = GuardrailAction.Violation,
        string name = "size")
    {
        if (maxChars < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxChars));
        }
        ArgumentException.ThrowIfNullOrWhiteSpace(field);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        MaxChars = maxChars;
        Field = field;
        Action = action;
        Name = name;
    }

    /// <inheritdoc />
    public string Name { get; }

    /// <summary>Maximum allowed length.</summary>
    public int MaxChars { get; }

    /// <summary>Inspected field name.</summary>
    public string Field { get; }

    /// <summary>Action returned when too long.</summary>
    public GuardrailAction Action { get; }

    /// <inheritdoc />
    public GuardrailDecision Check(object? data, IReadOnlyContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        string? value = null;
        if (data is string text)
        {
            value = text;
        }
        else if (data is not null)
        {
            var property = data.GetType().GetProperty(Field,
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance |
                System.Reflection.BindingFlags.IgnoreCase);
            if (property?.PropertyType == typeof(string) && property.GetMethod is not null)
            {
                value = property.GetValue(data) as string;
            }
        }
        if (value is null || value.Length <= MaxChars)
        {
            return new GuardrailDecision { Guardrail = Name };
        }
        return new GuardrailDecision
        {
            Action = Action,
            Reason = $"{Field} is {value.Length} chars (max {MaxChars})",
            Guardrail = Name,
        };
    }
}
