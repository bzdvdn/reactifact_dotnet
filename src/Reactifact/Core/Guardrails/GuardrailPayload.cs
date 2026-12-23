using System.Reflection;

namespace Reactifact;

internal static class GuardrailPayload
{
    public static IReadOnlyList<(string Field, string Value)> StringFields(
        object? data,
        IReadOnlyList<string>? fields = null)
    {
        if (data is null)
        {
            return [];
        }
        if (data is string text)
        {
            return [("", text)];
        }
        var type = data.GetType();
        var names = fields ?? type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(property => property.PropertyType == typeof(string) && property.GetMethod is not null)
            .Select(property => property.Name)
            .ToArray();
        var result = new List<(string, string)>();
        foreach (var name in names)
        {
            var property = type.GetProperty(name, BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase);
            if (property is { PropertyType: var propertyType } &&
                propertyType == typeof(string) &&
                property.GetMethod is not null &&
                property.GetValue(data) is string value)
            {
                result.Add((property.Name, value));
            }
        }
        return result;
    }

    public static object ReplaceFields(object? data, IReadOnlyDictionary<string, string> updates)
    {
        if (data is null)
        {
            return updates.TryGetValue("", out var bare) ? bare : "";
        }
        if (data is string original)
        {
            return updates.TryGetValue("", out var replacement) ? replacement : original;
        }
        var type = data.GetType();
        var cloneMethod = typeof(object).GetMethod("MemberwiseClone", BindingFlags.Instance | BindingFlags.NonPublic)
                          ?? throw new InvalidOperationException("MemberwiseClone is unavailable");
        var clone = cloneMethod.Invoke(data, null)
                    ?? throw new InvalidOperationException("failed to clone guardrail payload");
        foreach (var (field, value) in updates)
        {
            var property = type.GetProperty(field, BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase);
            if (property?.SetMethod is null)
            {
                continue;
            }
            property.SetValue(clone, value);
        }
        return clone;
    }
}
