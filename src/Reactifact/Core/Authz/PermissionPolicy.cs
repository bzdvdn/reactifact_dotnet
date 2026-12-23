namespace Reactifact;

/// <summary>
/// Capability-based permissions: a capability grants <c>action:resource</c>
/// patterns such as <c>run:*</c>, <c>create:Answer</c> or <c>*</c>.
/// </summary>
public sealed class PermissionPolicy : IAuthorizer
{
    private readonly IReadOnlyDictionary<string, IReadOnlyList<string>> _grants;

    /// <summary>Creates a permission policy.</summary>
    /// <param name="grants">Capability name to granted action/resource patterns.</param>
    /// <param name="defaultAllow">When true, unknown/anonymous principals are allowed (default false).</param>
    public PermissionPolicy(
        IReadOnlyDictionary<string, IEnumerable<string>> grants,
        bool defaultAllow = false)
    {
        ArgumentNullException.ThrowIfNull(grants);
        _grants = grants.ToDictionary(
            pair => pair.Key,
            pair => (IReadOnlyList<string>)pair.Value.ToArray(),
            StringComparer.Ordinal);
        DefaultAllow = defaultAllow;
    }

    /// <summary>Default decision for unknown/anonymous principals.</summary>
    public bool DefaultAllow { get; }

    /// <summary>Configured capability grants.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> Grants => _grants;

    /// <inheritdoc />
    public bool Authorize(Principal? principal, string action, string resource)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(action);
        ArgumentException.ThrowIfNullOrWhiteSpace(resource);
        if (principal is null)
        {
            return DefaultAllow;
        }
        foreach (var capability in principal.Capabilities)
        {
            if (!_grants.TryGetValue(capability, out var patterns))
            {
                continue;
            }
            foreach (var pattern in patterns)
            {
                if (Matches(pattern, action, resource))
                {
                    return true;
                }
            }
        }
        return DefaultAllow;
    }

    /// <summary>Throws <see cref="AuthorizationError"/> when the principal is denied.</summary>
    public void Require(Principal? principal, string action, string resource)
    {
        if (!Authorize(principal, action, resource))
        {
            throw new AuthorizationError(action, resource, principal);
        }
    }

    private static bool Matches(string pattern, string action, string resource)
    {
        if (string.Equals(pattern, "*", StringComparison.Ordinal))
        {
            return true;
        }
        var separator = pattern.IndexOf(':');
        if (separator < 0)
        {
            return string.Equals(pattern, action, StringComparison.Ordinal);
        }
        var allowedAction = pattern[..separator];
        var allowedResource = pattern[(separator + 1)..];
        return (allowedAction == "*" || string.Equals(allowedAction, action, StringComparison.Ordinal)) &&
               (allowedResource == "*" || string.Equals(allowedResource, resource, StringComparison.Ordinal));
    }
}
