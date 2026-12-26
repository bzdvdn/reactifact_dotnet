namespace Reactifact.DevOps;

/// <summary>Demo identities and authorization policy for the DevOps assistant.</summary>
public static class DevOpsPolicy
{
    /// <summary>Demo principals keyed by X-User value.</summary>
    public static IReadOnlyDictionary<string, Principal> Principals { get; } =
        new Dictionary<string, Principal>(StringComparer.Ordinal)
        {
            ["admin1"] = new Principal("admin1", ["admin"]),
            ["admin2"] = new Principal("admin2", ["analyst"]),
        };

    /// <summary>Permission policy: admin may do everything; analyst cannot run ansible.</summary>
    public static PermissionPolicy Policy { get; } = new(
        new Dictionary<string, IEnumerable<string>>
        {
            ["admin"] = ["*"],
            ["analyst"] =
            [
                "run:route",
                "run:reply",
                "run:k8s",
                "run:gitlab",
                "run:render",
                "run:memory",
                "run:k8s:tool",
                "run:k8s:report",
                "run:gitlab:tool",
                "run:gitlab:report",
                "read:*",
                "create:*",
                "update:*",
                "execute:kubectl_get",
                "execute:gitlab_search",
                "execute:gitlab_pipeline",
            ],
        });

    /// <summary>Resolves a principal by demo user name.</summary>
    /// <exception cref="ArgumentException">The user is unknown.</exception>
    public static Principal PrincipalFor(string user) =>
        Principals.TryGetValue(user, out var principal)
            ? principal
            : throw new ArgumentException($"unknown devops user '{user}'", nameof(user));

    /// <summary>Reads a demo identity from an optional request mapping (defaults to admin1).</summary>
    public static string UserFromRequest(IReadOnlyDictionary<string, object?>? request = null)
    {
        if (request is not null &&
            request.TryGetValue("user", out var value) &&
            value is string user &&
            Principals.ContainsKey(user))
        {
            return user;
        }
        return "admin1";
    }
}
