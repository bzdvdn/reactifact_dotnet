using System.Reflection;

namespace Reactifact;

/// <summary>
/// Explicit policy for a join whose key matches more than one artifact of the
/// same type. The default is <see cref="Error"/>; opt into <see cref="LatestBy(string)"/>
/// or <see cref="FromSelector"/> only when deterministic precedence is a real
/// business rule.
/// </summary>
public sealed class JoinDuplicatePolicy
{
    private enum PolicyKind
    {
        Error,
        LatestBy,
        Selector,
    }

    private readonly PolicyKind _kind;
    private readonly Func<IArtifact, object?>? _valueSelector;
    private readonly string? _field;
    private readonly Func<string, IReadOnlyList<IArtifact>, IArtifact>? _selector;

    private JoinDuplicatePolicy(
        PolicyKind kind,
        string name,
        Func<IArtifact, object?>? valueSelector = null,
        string? field = null,
        Func<string, IReadOnlyList<IArtifact>, IArtifact>? selector = null)
    {
        _kind = kind;
        _valueSelector = valueSelector;
        _field = field;
        _selector = selector;
        PolicyName = name;
    }

    /// <summary>Fail loud with <see cref="AmbiguousJoinError"/> when duplicates match a join key.</summary>
    public static JoinDuplicatePolicy Error { get; } = new(PolicyKind.Error, "error");

    /// <summary>Pick the latest candidate by <see cref="IArtifact.CreatedAt"/>.</summary>
    public static JoinDuplicatePolicy Latest => LatestByCreatedAt;

    /// <summary>Pick the candidate with the highest artifact version.</summary>
    public static JoinDuplicatePolicy LatestByVersion => LatestBy("version");

    /// <summary>Pick the candidate with the latest artifact creation time.</summary>
    public static JoinDuplicatePolicy LatestByCreatedAt => LatestBy("created_at");

    /// <summary>Pick the latest candidate using a key selector; ties break by artifact id.</summary>
    public static JoinDuplicatePolicy LatestBy(Func<IArtifact, object?> selector)
    {
        ArgumentNullException.ThrowIfNull(selector);
        return new JoinDuplicatePolicy(PolicyKind.LatestBy, "latest", valueSelector: selector);
    }

    /// <summary>
    /// Pick the latest candidate by an artifact or payload field name
    /// (<c>version</c>, <c>created_at</c>, or a domain payload property).
    /// </summary>
    public static JoinDuplicatePolicy LatestBy(string field)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(field);
        return new JoinDuplicatePolicy(PolicyKind.LatestBy, "latest", field: field);
    }

    /// <summary>
    /// Pick a candidate with a custom selector receiving the join key and all
    /// candidates; the selector must return one of the candidates.
    /// </summary>
    public static JoinDuplicatePolicy FromSelector(
        Func<string, IReadOnlyList<IArtifact>, IArtifact> selector)
    {
        ArgumentNullException.ThrowIfNull(selector);
        return new JoinDuplicatePolicy(PolicyKind.Selector, "selector", selector: selector);
    }

    internal string PolicyName { get; }

    internal IArtifact Select(string key, IReadOnlyList<IArtifact> candidates)
    {
        if (candidates.Count == 0)
        {
            throw new ArgumentException("a duplicate policy needs at least one candidate", nameof(candidates));
        }
        if (candidates.Count == 1)
        {
            return candidates[0];
        }
        if (_kind == PolicyKind.Error)
        {
            throw AmbiguousJoinError.FromArtifacts(key, candidates, PolicyName);
        }
        if (_kind == PolicyKind.Selector)
        {
            var selected = _selector!(key, candidates);
            if (selected is null || !candidates.Any(candidate => candidate.Id == selected.Id))
            {
                throw new InvalidOperationException(
                    "join onDuplicate selector must return one of the candidate artifacts");
            }
            return selected;
        }
        var valueSelector = _valueSelector ?? (artifact => ResolveField(artifact, _field!));
        var best = candidates[0];
        for (var index = 1; index < candidates.Count; index++)
        {
            if (CompareCandidates(candidates[index], best, valueSelector) > 0)
            {
                best = candidates[index];
            }
        }
        return best;
    }

    private static int CompareCandidates(
        IArtifact left,
        IArtifact right,
        Func<IArtifact, object?> selector)
    {
        var leftValue = selector(left);
        var rightValue = selector(right);
        if (leftValue is null || rightValue is null)
        {
            if (leftValue is null && rightValue is not null)
            {
                return -1;
            }
            if (leftValue is not null && rightValue is null)
            {
                return 1;
            }
        }
        else
        {
            var comparison = Comparer<object?>.Default.Compare(leftValue, rightValue);
            if (comparison != 0)
            {
                return comparison;
            }
        }
        return string.CompareOrdinal(left.Id, right.Id);
    }

    private static object? ResolveField(IArtifact artifact, string field)
    {
        var normalized = Normalize(field);
        var property = FindProperty(artifact.GetType(), normalized)
                       ?? FindProperty(artifact.Data?.GetType() ?? typeof(object), normalized)
                       ?? throw new ArgumentException($"artifact has no field '{field}'", nameof(field));
        return property.GetValue(property.DeclaringType == artifact.GetType() ? artifact : artifact.Data);
    }

    private static PropertyInfo? FindProperty(Type type, string normalized) =>
        type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .FirstOrDefault(property => Normalize(property.Name) == normalized);

    private static string Normalize(string name)
    {
        var builder = new System.Text.StringBuilder(name.Length);
        foreach (var ch in name)
        {
            if (ch is not ('_' or '-'))
            {
                builder.Append(char.ToLowerInvariant(ch));
            }
        }
        return builder.ToString();
    }
}
