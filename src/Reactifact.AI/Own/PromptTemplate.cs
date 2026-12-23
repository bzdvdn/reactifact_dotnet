using System.Globalization;
using System.Reflection;
using System.Text;

namespace Reactifact.AI;

/// <summary>
/// Small prompt template using <c>{name}</c> placeholders, optional
/// <c>{name:format}</c> and <c>{{</c>/<c>}}</c> escapes. Values can come from
/// a dictionary or object properties.
/// </summary>
public sealed class PromptTemplate
{
    private PromptTemplate(string template) => Template = template;

    /// <summary>Original template text.</summary>
    public string Template { get; }

    /// <summary>Creates a template value.</summary>
    public static PromptTemplate Parse(string template)
    {
        ArgumentNullException.ThrowIfNull(template);
        return new PromptTemplate(template);
    }

    /// <summary>Renders the template from a dictionary of placeholder values.</summary>
    public string Render(IReadOnlyDictionary<string, object?> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        var output = new StringBuilder(Template.Length);
        for (var i = 0; i < Template.Length; i++)
        {
            var ch = Template[i];
            if (ch == '{')
            {
                if (i + 1 < Template.Length && Template[i + 1] == '{')
                {
                    output.Append('{');
                    i++;
                    continue;
                }
                var close = Template.IndexOf('}', i + 1);
                if (close < 0)
                {
                    throw new FormatException($"unclosed '{{' at position {i} in prompt template");
                }
                var token = Template[(i + 1)..close].Trim();
                if (token.Length == 0)
                {
                    throw new FormatException("empty placeholder in prompt template");
                }
                var colon = token.IndexOf(':');
                var name = (colon >= 0 ? token[..colon] : token).Trim();
                var format = colon >= 0 ? token[(colon + 1)..] : null;
                if (!TryGetValue(values, name, out var value))
                {
                    throw new KeyNotFoundException($"prompt template placeholder '{name}' has no value");
                }
                if (value is null)
                {
                    output.Append("");
                }
                else if (format is not null && value is IFormattable formattable)
                {
                    output.Append(formattable.ToString(format, CultureInfo.InvariantCulture));
                }
                else
                {
                    output.Append(Convert.ToString(value, CultureInfo.InvariantCulture));
                }
                i = close;
            }
            else if (ch == '}')
            {
                if (i + 1 < Template.Length && Template[i + 1] == '}')
                {
                    output.Append('}');
                    i++;
                    continue;
                }
                throw new FormatException($"unmatched '}}' at position {i} in prompt template");
            }
            else
            {
                output.Append(ch);
            }
        }
        return output.ToString();
    }

    /// <summary>Renders the template from public properties of <paramref name="model"/>.</summary>
    public string Render(object model)
    {
        ArgumentNullException.ThrowIfNull(model);
        if (model is IReadOnlyDictionary<string, object?> dictionary)
        {
            return Render(dictionary);
        }
        var values = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        foreach (var property in model.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (property.CanRead && property.GetIndexParameters().Length == 0)
            {
                values[property.Name] = property.GetValue(model);
            }
        }
        return Render(values);
    }

    private static bool TryGetValue(IReadOnlyDictionary<string, object?> values, string name, out object? value)
    {
        if (values.TryGetValue(name, out value))
        {
            return true;
        }
        foreach (var pair in values)
        {
            if (string.Equals(pair.Key, name, StringComparison.OrdinalIgnoreCase))
            {
                value = pair.Value;
                return true;
            }
        }
        value = null;
        return false;
    }
}
