using System.Reflection;

namespace Reactifact;

/// <summary>Reads correlation scope values from artifact payloads.</summary>
internal static class ScopeValues
{
    public static object? Value(Scope scope, IArtifact trigger)
    {
        if (scope.Owner is { } owner && owner.IsInstanceOfType(trigger.Data))
        {
            return trigger.Id;
        }
        if (scope.Key is { } key)
        {
            return key(trigger.Data);
        }
        if (TryFieldValue(trigger.Data, scope, out var value))
        {
            return value;
        }
        throw new InvalidOperationException(
            $"scope field '{scope.Field}' was not found on payload type '{trigger.Data.GetType().Name}'");
    }

    public static bool Matches(Scope scope, IArtifact artifact, object? expected)
    {
        if (scope.Owner is { } owner)
        {
            if (owner.IsInstanceOfType(artifact.Data))
            {
                return Equals(artifact.Id, expected);
            }
            if (scope.Key is { } ownerKey)
            {
                return Equals(ownerKey(artifact.Data), expected);
            }
            return TryFieldValue(artifact.Data, scope, out var ownerValue) && Equals(ownerValue, expected);
        }
        if (scope.Key is { } key)
        {
            return Equals(key(artifact.Data), expected);
        }
        return TryFieldValue(artifact.Data, scope, out var value) && Equals(value, expected);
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

    private static bool TryFieldValue(object data, Scope scope, out object? value)
    {
        if (scope.Field.Length > 0 && TryRead(data, scope.Field, out value) && value is not null)
        {
            return true;
        }
        foreach (var alias in scope.Aliases)
        {
            if (TryRead(data, alias, out value) && value is not null)
            {
                return true;
            }
        }
        value = null;
        return false;
    }
}
