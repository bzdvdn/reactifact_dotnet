namespace Reactifact.Knowledge;

/// <summary>Shared metadata filter and ACL visibility helpers for index backends.</summary>
public static class FilterSupport
{
    /// <summary>True when every metadata filter matches.</summary>
    public static bool Matches(IReadOnlyDictionary<string, object?> metadata, IReadOnlyDictionary<string, string>? filters)
    {
        if (filters is null || filters.Count == 0)
        {
            return true;
        }
        foreach (var pair in filters)
        {
            if (!metadata.TryGetValue(pair.Key, out var value) ||
                !string.Equals(ValueText(value), pair.Value, StringComparison.Ordinal))
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>True when a point is visible to the supplied principals (null means unfiltered).</summary>
    public static bool AclVisible(IReadOnlyDictionary<string, object?> metadata, IReadOnlyList<string>? principals)
    {
        if (principals is null)
        {
            return true;
        }
        if (!metadata.TryGetValue("acl", out var value) || value is null)
        {
            return true;
        }
        var allowed = value switch
        {
            string single => new[] { single },
            System.Text.Json.JsonElement { ValueKind: System.Text.Json.JsonValueKind.Array } element =>
                element.EnumerateArray().Select(item => item.ValueKind == System.Text.Json.JsonValueKind.String
                    ? item.GetString() ?? "" : item.GetRawText()).ToArray(),
            System.Text.Json.JsonElement element when element.ValueKind == System.Text.Json.JsonValueKind.String =>
                new[] { element.GetString() ?? "" },
            IEnumerable<string> many => many.ToArray(),
            System.Collections.IEnumerable sequence => sequence.Cast<object?>().Select(item => ValueText(item)).ToArray(),
            _ => Array.Empty<string>(),
        };
        if (allowed.Length == 0)
        {
            return true;
        }
        return allowed.Any(principal => principals.Contains(principal, StringComparer.Ordinal));
    }

    private static string ValueText(object? value) => value switch
    {
        null => "",
        string text => text,
        System.Text.Json.JsonElement element => element.ValueKind == System.Text.Json.JsonValueKind.String
            ? element.GetString() ?? ""
            : element.GetRawText(),
        _ => Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? "",
    };
}
