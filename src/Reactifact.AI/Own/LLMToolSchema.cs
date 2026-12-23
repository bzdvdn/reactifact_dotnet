using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Text.Json;

namespace Reactifact.AI;

internal static class LLMToolSchema
{
    public static string BuildObjectSchema(ParameterInfo[] parameters, ISet<ParameterInfo> injected)
    {
        var properties = new Dictionary<string, object?>(StringComparer.Ordinal);
        var required = new List<string>();
        foreach (var parameter in parameters)
        {
            if (injected.Contains(parameter) || parameter.ParameterType == typeof(CancellationToken))
            {
                continue;
            }
            var name = JsonNamingPolicy.CamelCase.ConvertName(parameter.Name ?? $"arg{parameter.Position}");
            var schema = ForType(parameter.ParameterType, depth: 0);
            if (parameter.HasDefaultValue)
            {
                schema["default"] = parameter.DefaultValue;
            }
            properties[name] = schema;
            var nullable = Nullable.GetUnderlyingType(parameter.ParameterType) is not null;
            if (!parameter.HasDefaultValue && !parameter.IsOptional && !nullable)
            {
                required.Add(name);
            }
        }
        var root = new Dictionary<string, object?>
        {
            ["type"] = "object",
            ["properties"] = properties,
        };
        if (required.Count > 0)
        {
            root["required"] = required;
        }
        return JsonSerializer.Serialize(root, JsonDefaults.Options);
    }

    private static Dictionary<string, object?> ForType(Type type, int depth)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (type == typeof(string) || type == typeof(char) || type == typeof(Guid) || type == typeof(DateTime) ||
            type == typeof(DateTimeOffset) || type == typeof(TimeSpan))
        {
            return new Dictionary<string, object?> { ["type"] = "string" };
        }
        if (type == typeof(bool))
        {
            return new Dictionary<string, object?> { ["type"] = "boolean" };
        }
        if (type == typeof(byte) || type == typeof(sbyte) || type == typeof(short) || type == typeof(ushort) ||
            type == typeof(int) || type == typeof(uint) || type == typeof(long) || type == typeof(ulong))
        {
            return new Dictionary<string, object?> { ["type"] = "integer" };
        }
        if (type == typeof(float) || type == typeof(double) || type == typeof(decimal))
        {
            return new Dictionary<string, object?> { ["type"] = "number" };
        }
        if (type.IsEnum)
        {
            return new Dictionary<string, object?>
            {
                ["type"] = "string",
                ["enum"] = Enum.GetNames(type),
            };
        }
        if (type.IsArray)
        {
            return new Dictionary<string, object?>
            {
                ["type"] = "array",
                ["items"] = depth >= 4 ? new Dictionary<string, object?>() : ForType(type.GetElementType()!, depth + 1),
            };
        }
        if (typeof(IEnumerable).IsAssignableFrom(type) && type != typeof(string))
        {
            var element = type.IsGenericType ? type.GetGenericArguments()[0] : typeof(object);
            return new Dictionary<string, object?>
            {
                ["type"] = "array",
                ["items"] = depth >= 4 ? new Dictionary<string, object?>() : ForType(element, depth + 1),
            };
        }
        if (depth >= 4)
        {
            return new Dictionary<string, object?> { ["type"] = "object" };
        }
        var properties = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (!property.CanRead || property.GetIndexParameters().Length > 0)
            {
                continue;
            }
            var name = JsonNamingPolicy.CamelCase.ConvertName(property.Name);
            properties[name] = ForType(property.PropertyType, depth + 1);
        }
        return new Dictionary<string, object?>
        {
            ["type"] = "object",
            ["properties"] = properties,
        };
    }

    internal static string BuildTypeSchema(Type type) =>
        JsonSerializer.Serialize(ForType(type, 0), JsonDefaults.Options);

    public static string DescribeType(Type type) =>
        type.ToString() is { Length: > 0 } name ? name : type.Name;
}

internal static class JsonValueReader
{
    public static bool TryGetProperty(JsonElement element, string name, out JsonElement value)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidOperationException("tool arguments must be a JSON object");
        }
        if (element.TryGetProperty(name, out value))
        {
            return true;
        }
        var camel = char.ToLowerInvariant(name[0]) + name[1..];
        if (camel != name && element.TryGetProperty(camel, out value))
        {
            return true;
        }
        foreach (var property in element.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = property.Value;
                return true;
            }
        }
        value = default;
        return false;
    }

    public static object? ConvertDefault(ParameterInfo parameter)
    {
        if (!parameter.HasDefaultValue)
        {
            return null;
        }
        if (parameter.DefaultValue is null)
        {
            return null;
        }
        var target = Nullable.GetUnderlyingType(parameter.ParameterType) ?? parameter.ParameterType;
        if (target.IsInstanceOfType(parameter.DefaultValue))
        {
            return parameter.DefaultValue;
        }
        if (parameter.DefaultValue is Enum && target == typeof(string))
        {
            return parameter.DefaultValue.ToString();
        }
        if (parameter.DefaultValue is IConvertible && typeof(IConvertible).IsAssignableFrom(target))
        {
            return Convert.ChangeType(parameter.DefaultValue, target, CultureInfo.InvariantCulture);
        }
        return parameter.DefaultValue;
    }
}
