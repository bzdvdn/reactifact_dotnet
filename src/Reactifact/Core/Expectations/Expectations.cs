using System.Collections;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Reactifact;

/// <summary>
/// Builds content-addressed expectation manifests and evaluates typed
/// expectations over artifact payloads using System.Text.Json field paths.
/// </summary>
public static class Expectations
{
    private const string ManifestDomain = "reactifact-expectations-v1";
    private static readonly object Missing = new();

    /// <summary>
    /// Builds a deterministic manifest sorted by expectation id.
    /// </summary>
    /// <exception cref="ArgumentException">An expectation is invalid or ids are duplicated.</exception>
    public static ExpectationManifest BuildManifest(IEnumerable<Expectation> expectations)
    {
        ArgumentNullException.ThrowIfNull(expectations);
        var items = expectations.ToArray();
        var errors = Validate(items);
        if (errors.Count > 0)
        {
            throw new ArgumentException(string.Join("; ", errors), nameof(expectations));
        }
        return BuildValidated(items);
    }

    /// <summary>
    /// Validates expectations and builds a manifest; returns validation errors
    /// instead of throwing. Invalid input yields an empty manifest with an empty hash.
    /// </summary>
    internal static ExpectationManifest BuildManifest(
        IEnumerable<Expectation> expectations,
        out IReadOnlyList<string> errors)
    {
        var items = expectations.ToArray();
        var found = Validate(items);
        if (found.Count > 0)
        {
            errors = found;
            return new ExpectationManifest();
        }
        errors = [];
        return BuildValidated(items);
    }

    internal static IReadOnlyList<string> Validate(Expectation expectation)
    {
        ArgumentNullException.ThrowIfNull(expectation);
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(expectation.Id))
        {
            errors.Add("expectation id must be non-empty");
        }
        if (expectation.Op == ExpectationOp.Matches && !IsString(expectation.Value))
        {
            errors.Add("MATCHES expects a regex string value");
        }
        if (expectation.Op is ExpectationOp.In or ExpectationOp.NotIn && !IsMembershipValue(expectation.Value))
        {
            errors.Add("IN/NOT_IN expects a sequence/mapping/string value");
        }
        return errors;
    }

    /// <summary>
    /// Evaluates one expectation against an artifact payload. Returns null when
    /// the expectation targets another artifact type or the value passes.
    /// </summary>
    public static ExpectationResult? Evaluate(
        Expectation expectation,
        object data,
        string artifactId = "",
        string artifactType = "",
        int artifactVersion = 0,
        string manifestSha256 = "")
    {
        ArgumentNullException.ThrowIfNull(expectation);
        ArgumentNullException.ThrowIfNull(data);
        var validationErrors = Validate(expectation);
        if (validationErrors.Count > 0)
        {
            throw new ArgumentException(string.Join("; ", validationErrors), nameof(expectation));
        }
        var dataType = data.GetType();
        var actualType = string.IsNullOrEmpty(artifactType) ? dataType.Name : artifactType;
        if (!string.IsNullOrEmpty(expectation.ArtifactType) &&
            !MatchesArtifactType(expectation.ArtifactType, dataType, actualType))
        {
            return null;
        }
        var root = data is JsonElement element
            ? element
            : JsonSerializer.SerializeToElement(data, dataType, JsonDefaults.Options);
        var found = TryResolveField(root, expectation.Field, out var raw);
        var actual = found ? NormalizeElement(raw) : Missing;
        var expected = NormalizeValue(expectation.Value);
        var (passed, error) = Compare(expectation.Op, actual, expected);
        var expectedShow = expectation.Op is ExpectationOp.Exists or ExpectationOp.NotExists
            ? ""
            : DisplayValue(expectation.Value);
        var actualShow = ReferenceEquals(actual, Missing) ? "<missing>" : DisplayValue(actual);
        var message = "";
        if (!passed)
        {
            var target = string.IsNullOrEmpty(expectation.Field) ? "artifact" : expectation.Field;
            if (!string.IsNullOrEmpty(expectation.Message))
            {
                message = expectation.Message;
            }
            else if (!string.IsNullOrEmpty(error))
            {
                message = $"{target}: {error}";
            }
            else
            {
                message = $"{target}: expected {ToWireValue(expectation.Op)} {expectedShow}, got {actualShow}";
            }
        }
        return new ExpectationResult
        {
            ExpectationId = expectation.Id,
            ArtifactId = artifactId,
            ArtifactType = actualType,
            ArtifactVersion = artifactVersion,
            Passed = passed,
            Op = expectation.Op,
            Field = expectation.Field,
            Expected = expectedShow,
            Actual = actualShow,
            Message = message,
            ManifestSha256 = manifestSha256,
        };
    }

    /// <summary>Evaluates one expectation against an artifact handle.</summary>
    public static ExpectationResult? Evaluate(
        Expectation expectation,
        IArtifact artifact,
        string manifestSha256 = "")
    {
        ArgumentNullException.ThrowIfNull(expectation);
        ArgumentNullException.ThrowIfNull(artifact);
        return Evaluate(expectation, artifact.Data, artifact.Id, artifact.DataType.Name, artifact.Version,
            manifestSha256);
    }

    internal static string ToWireValue(ExpectationOp op) => op switch
    {
        ExpectationOp.Eq => "eq",
        ExpectationOp.Ne => "ne",
        ExpectationOp.In => "in",
        ExpectationOp.NotIn => "not_in",
        ExpectationOp.Exists => "exists",
        ExpectationOp.NotExists => "not_exists",
        ExpectationOp.Gt => "gt",
        ExpectationOp.Ge => "ge",
        ExpectationOp.Lt => "lt",
        ExpectationOp.Le => "le",
        ExpectationOp.Contains => "contains",
        ExpectationOp.Matches => "matches",
        _ => op.ToString(),
    };

    internal static string DisplayValue(object? value)
    {
        if (ReferenceEquals(value, Missing))
        {
            return "<missing>";
        }
        if (value is null)
        {
            return "null";
        }
        if (value is string text)
        {
            return text;
        }
        if (value is JsonElement element)
        {
            return element.ValueKind == JsonValueKind.String
                ? element.GetString() ?? ""
                : CanonicalJson.Serialize(CanonicalJson.ToNode(element));
        }
        try
        {
            return CanonicalJson.Serialize(value);
        }
        catch (Exception)
        {
            return value.ToString() ?? "";
        }
    }

    private static ExpectationManifest BuildValidated(IReadOnlyList<Expectation> items)
    {
        var sorted = items.OrderBy(item => item.Id, StringComparer.Ordinal).ToArray();
        var array = new JsonArray();
        foreach (var item in sorted)
        {
            array.Add(CanonicalJson.ToNode(item));
        }
        var payload = new JsonObject
        {
            ["schemaVersion"] = 1,
            ["expectations"] = array,
        };
        var hash = Hashing.Sha256Hex(ManifestDomain + "\n" + CanonicalJson.Serialize(payload));
        return new ExpectationManifest
        {
            SchemaVersion = 1,
            Expectations = sorted,
            ManifestSha256 = hash,
        };
    }

    private static List<string> Validate(IReadOnlyList<Expectation> items)
    {
        var errors = new List<string>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in items)
        {
            if (item is null)
            {
                errors.Add("expectation must not be null");
                continue;
            }
            foreach (var error in Validate(item))
            {
                errors.Add(string.IsNullOrWhiteSpace(item.Id) ? error : $"expectation '{item.Id}': {error}");
            }
            if (!string.IsNullOrWhiteSpace(item.Id) && !ids.Add(item.Id))
            {
                seen.Add(item.Id);
            }
        }
        if (seen.Count > 0)
        {
            errors.Add($"duplicate expectation id(s): {string.Join(", ", seen.OrderBy(id => id, StringComparer.Ordinal))}");
        }
        return errors;
    }

    private static bool MatchesArtifactType(string expected, Type dataType, string actualType)
    {
        if (string.Equals(expected, actualType, StringComparison.Ordinal) ||
            string.Equals(expected, dataType.Name, StringComparison.Ordinal) ||
            string.Equals(expected, dataType.FullName, StringComparison.Ordinal) ||
            string.Equals(expected, ArtifactTypes.IdOf(dataType), StringComparison.Ordinal))
        {
            return true;
        }
        return false;
    }

    private static bool TryResolveField(JsonElement root, string field, out JsonElement value)
    {
        value = root;
        if (string.IsNullOrEmpty(field))
        {
            return true;
        }
        var current = root;
        foreach (var part in field.Split('.'))
        {
            if (part.Length == 0)
            {
                return false;
            }
            if (current.ValueKind == JsonValueKind.Object)
            {
                if (current.TryGetProperty(part, out var next))
                {
                    current = next;
                    continue;
                }
                var matched = false;
                foreach (var property in current.EnumerateObject())
                {
                    if (string.Equals(property.Name, part, StringComparison.OrdinalIgnoreCase))
                    {
                        current = property.Value;
                        matched = true;
                        break;
                    }
                }
                if (!matched)
                {
                    return false;
                }
            }
            else if (current.ValueKind == JsonValueKind.Array)
            {
                if (!int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out var index) ||
                    index < 0 || index >= current.GetArrayLength())
                {
                    return false;
                }
                current = current[index];
            }
            else
            {
                return false;
            }
        }
        value = current;
        return true;
    }

    private static object? NormalizeElement(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Null or JsonValueKind.Undefined => null,
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.String => element.GetString() ?? "",
        JsonValueKind.Number => element.TryGetInt64(out var integer)
            ? integer
            : element.TryGetDecimal(out var exact) ? exact : element.GetDouble(),
        JsonValueKind.Array => element.EnumerateArray().Select(NormalizeElement).ToList(),
        JsonValueKind.Object => element.EnumerateObject()
            .ToDictionary(property => property.Name, property => NormalizeElement(property.Value),
                StringComparer.Ordinal),
        _ => null,
    };

    private static object? NormalizeValue(object? value)
    {
        if (value is JsonElement element)
        {
            return NormalizeElement(element);
        }
        if (value is null or string or bool or byte or sbyte or short or ushort or int or uint or long or ulong
            or float or double or decimal)
        {
            return value;
        }
        if (value is IDictionary dictionary)
        {
            var result = new Dictionary<string, object?>(StringComparer.Ordinal);
            foreach (DictionaryEntry entry in dictionary)
            {
                result[entry.Key.ToString() ?? ""] = NormalizeValue(entry.Value);
            }
            return result;
        }
        if (value is IEnumerable sequence)
        {
            var result = new List<object?>();
            foreach (var item in sequence)
            {
                result.Add(NormalizeValue(item));
            }
            return result;
        }
        return value;
    }

    private static (bool Passed, string Error) Compare(ExpectationOp op, object? actual, object? expected)
    {
        if (op == ExpectationOp.Exists)
        {
            return (!ReferenceEquals(actual, Missing) && actual is not null, "");
        }
        if (op == ExpectationOp.NotExists)
        {
            return (ReferenceEquals(actual, Missing) || actual is null, "");
        }
        if (ReferenceEquals(actual, Missing))
        {
            return (false, "field is missing");
        }
        try
        {
            switch (op)
            {
                case ExpectationOp.Eq:
                    return (ValuesEqual(actual, expected), "");
                case ExpectationOp.Ne:
                    return (!ValuesEqual(actual, expected), "");
                case ExpectationOp.In:
                    return Membership(actual, expected, negate: false);
                case ExpectationOp.NotIn:
                    return Membership(actual, expected, negate: true);
                case ExpectationOp.Gt:
                case ExpectationOp.Ge:
                case ExpectationOp.Lt:
                case ExpectationOp.Le:
                    return Order(op, actual, expected);
                case ExpectationOp.Contains:
                    return Contains(actual, expected);
                case ExpectationOp.Matches:
                    if (actual is null)
                    {
                        return (false, "");
                    }
                    var pattern = expected as string ?? expected?.ToString() ?? "";
                    var input = actual as string ?? DisplayValue(actual);
                    return (Regex.IsMatch(input, pattern), "");
                default:
                    return (false, "");
            }
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or FormatException)
        {
            return (false, $"comparison error: {ex.GetType().Name}: {ex.Message}");
        }
    }

    private static (bool Passed, string Error) Membership(object? actual, object? expected, bool negate)
    {
        bool found;
        if (expected is string expectedText)
        {
            if (actual is not string actualText)
            {
                return (false, $"comparison error: TypeError: '{actual?.GetType().Name ?? "null"}' is not a string");
            }
            found = expectedText.Contains(actualText, StringComparison.Ordinal);
        }
        else if (expected is IDictionary dictionary)
        {
            found = false;
            foreach (DictionaryEntry entry in dictionary)
            {
                if (ValuesEqual(actual, NormalizeValue(entry.Key)))
                {
                    found = true;
                    break;
                }
            }
        }
        else if (expected is IEnumerable sequence)
        {
            found = false;
            foreach (var item in sequence)
            {
                if (ValuesEqual(actual, NormalizeValue(item)))
                {
                    found = true;
                    break;
                }
            }
        }
        else
        {
            return (false, "comparison error: TypeError: expected value is not iterable");
        }
        return (negate ? !found : found, "");
    }

    private static (bool Passed, string Error) Contains(object? actual, object? expected)
    {
        if (actual is string text)
        {
            if (expected is not string part)
            {
                return (false, "comparison error: TypeError: substring must be a string");
            }
            return (text.Contains(part, StringComparison.Ordinal), "");
        }
        if (actual is IDictionary dictionary)
        {
            return (dictionary.Keys.Cast<object?>().Any(key => ValuesEqual(key, expected)), "");
        }
        if (actual is IEnumerable sequence)
        {
            return (sequence.Cast<object?>().Any(item => ValuesEqual(NormalizeValue(item), expected)), "");
        }
        return (false, "comparison error: TypeError: value is not iterable");
    }

    private static (bool Passed, string Error) Order(ExpectationOp op, object? actual, object? expected)
    {
        int comparison;
        if (TryNumber(actual, out var leftNumber) && TryNumber(expected, out var rightNumber))
        {
            comparison = leftNumber.CompareTo(rightNumber);
        }
        else if (actual is string leftText && expected is string rightText)
        {
            comparison = string.CompareOrdinal(leftText, rightText);
        }
        else if (actual is IComparable comparable && expected is not null &&
                 actual.GetType() == expected.GetType())
        {
            comparison = comparable.CompareTo(expected);
        }
        else
        {
            return (false, "comparison error: TypeError: values are not comparable");
        }
        var passed = op switch
        {
            ExpectationOp.Gt => comparison > 0,
            ExpectationOp.Ge => comparison >= 0,
            ExpectationOp.Lt => comparison < 0,
            ExpectationOp.Le => comparison <= 0,
            _ => false,
        };
        return (passed, "");
    }

    private static bool ValuesEqual(object? left, object? right)
    {
        if (left is null || right is null)
        {
            return left is null && right is null;
        }
        left = NormalizeValue(left);
        right = NormalizeValue(right);
        if (left is null || right is null)
        {
            return left is null && right is null;
        }
        if (TryNumber(left, out var leftNumber) && TryNumber(right, out var rightNumber))
        {
            return leftNumber == rightNumber;
        }
        if (left is string leftText && right is string rightText)
        {
            return string.Equals(leftText, rightText, StringComparison.Ordinal);
        }
        if (left is bool leftBool && right is bool rightBool)
        {
            return leftBool == rightBool;
        }
        if (left is IDictionary leftMap && right is IDictionary rightMap)
        {
            if (leftMap.Count != rightMap.Count)
            {
                return false;
            }
            foreach (DictionaryEntry entry in leftMap)
            {
                if (!rightMap.Contains(entry.Key) || !ValuesEqual(entry.Value, rightMap[entry.Key]))
                {
                    return false;
                }
            }
            return true;
        }
        if (left is IEnumerable leftSeq && right is IEnumerable rightSeq)
        {
            var leftItems = leftSeq.Cast<object?>().ToArray();
            var rightItems = rightSeq.Cast<object?>().ToArray();
            if (leftItems.Length != rightItems.Length)
            {
                return false;
            }
            for (var i = 0; i < leftItems.Length; i++)
            {
                if (!ValuesEqual(leftItems[i], rightItems[i]))
                {
                    return false;
                }
            }
            return true;
        }
        return left.Equals(right);
    }

    private static bool TryNumber(object? value, out double number)
    {
        switch (value)
        {
            case byte or sbyte or short or ushort or int or uint or long or ulong or float or double or decimal:
                number = Convert.ToDouble(value, CultureInfo.InvariantCulture);
                return true;
            default:
                number = 0;
                return false;
        }
    }

    private static bool IsString(object? value) =>
        value is string || value is JsonElement { ValueKind: JsonValueKind.String };

    private static bool IsMembershipValue(object? value)
    {
        if (value is null)
        {
            return false;
        }
        if (IsString(value) || value is IDictionary || value is IEnumerable)
        {
            return true;
        }
        if (value is JsonElement element)
        {
            return element.ValueKind is JsonValueKind.Array or JsonValueKind.Object or JsonValueKind.String;
        }
        return false;
    }
}
