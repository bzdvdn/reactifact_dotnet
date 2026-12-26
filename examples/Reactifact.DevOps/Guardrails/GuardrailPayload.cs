using System.Reflection;

namespace Reactifact.DevOps;

internal static class DevOpsGuardrailPayload
{
    public static string? TextOf(object? data)
    {
        if (data is string text)
        {
            return text;
        }
        if (data is null)
        {
            return null;
        }
        var property = data.GetType().GetProperty("Text",
            BindingFlags.Public | BindingFlags.Instance);
        return property?.PropertyType == typeof(string)
            ? property.GetValue(data) as string
            : null;
    }

    public static object WithText(object data, string text)
    {
        if (data is string)
        {
            return text;
        }
        var type = data.GetType();
        var clone = typeof(object).GetMethod("MemberwiseClone", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(data, null)!;
        var property = type.GetProperty("Text", BindingFlags.Public | BindingFlags.Instance)
                       ?? throw new InvalidOperationException($"{type.Name} has no Text property");
        property.SetValue(clone, text);
        return clone;
    }
}
