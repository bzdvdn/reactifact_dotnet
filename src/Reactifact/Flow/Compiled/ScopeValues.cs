using System.Reflection;

namespace Reactifact;

/// <summary>Reads correlation scope fields from artifact payloads.</summary>
internal static class ScopeValues
{
    public static object? Read(object data, string field)
    {
        if (TryRead(data, field, out var value))
        {
            return value;
        }
        throw new InvalidOperationException(
            $"scope field '{field}' was not found on payload type '{data.GetType().Name}'");
    }

    public static bool TryRead(object data, string field, out object? value)
    {
        var type = data.GetType();
        var property = type.GetProperty(field, BindingFlags.Public | BindingFlags.Instance)
                       ?? type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                           .FirstOrDefault(candidate =>
                               string.Equals(candidate.Name, field, StringComparison.OrdinalIgnoreCase));
        if (property is not null && property.GetIndexParameters().Length == 0)
        {
            value = property.GetValue(data);
            return true;
        }
        var fieldInfo = type.GetField(field, BindingFlags.Public | BindingFlags.Instance)
                        ?? type.GetFields(BindingFlags.Public | BindingFlags.Instance)
                            .FirstOrDefault(candidate =>
                                string.Equals(candidate.Name, field, StringComparison.OrdinalIgnoreCase));
        if (fieldInfo is not null)
        {
            value = fieldInfo.GetValue(data);
            return true;
        }
        value = null;
        return false;
    }

    public static bool Matches(object data, string field, object? expected) =>
        TryRead(data, field, out var value) && Equals(value, expected);
}
